using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Sy11a.Gate.GitProcess;

// The bounded runner every git read goes through: git by its full path
// (GitExecutable), no shell, one ArgumentList entry per argument, the
// environment set by GitEnvironment.Apply alone (#893) - every
// inherited GIT_* variable stripped, no lazy fetch, no replace
// objects, no transport, no prompt, and the shared `-c` pairs plus
// protocol.allow=never ahead of the arguments - with this runner's own
// two `-c` pairs behind them (no untracked cache, no path quoting),
// the whole run under one deadline and
// both pipes pumped by readers that count bytes and stop at a cap.
// Past a cap or the deadline the process TREE is killed - a git with a
// child of its own must not outlive the run - and the read fails closed
// as GitReadException naming the command and the reason, and carrying
// the kind of the breach (GitReadBreachKind): a caller that words the
// failure its own way reads the kind, not a word of the message.
// Nothing here trusts the repository under check: its config cannot
// override the forced settings, no value it holds reaches git as an
// option, and an answer that runs long or grows large is refused, not
// waited for.
//
// The one run that may fetch takes the other environment of the shared
// pass (GitEnvironment.ApplyAllowingFetch), which allows https alone
// and drops the protocol.allow=never of the local run; which of the
// two a run takes is the caller's word (GitRunOptions.Transport), not
// a word of the repository under check.
//
// The run itself - the start, the pumps, the wait under the deadline
// and the kill - is the bounded core's (BoundedChildCore), which holds
// it for every child the gate starts and not for git alone; this
// runner is what makes that core a git read: the program it resolves
// and checks, the environment it applies, the arguments it puts on the
// list and the refusal of a non-zero exit.
//
// Public (#1246): the assemblies that start a git of their own outside
// this one - Sy11a.Catalog's corpus fetch - reach the runner through
// this face, and not through an InternalsVisibleTo grant: only the run
// itself, its answer and its options are public, and the rest of the
// runner (the caps, the sanitiser, the tree kill) stays internal.
public static class BoundedGit
{
    // How long a run gets when the caller passes no deadline of its
    // own: the reads here are local and small (rev-parse, ls-tree,
    // cat-file under a cap), so half a minute is generous and bounded.
    private static readonly TimeSpan _defaultDeadline = TimeSpan.FromSeconds(30);

    // The cap of the diagnostic channel: stderr reaches the caller only
    // inside failure messages, and 64 KiB says everything a git error
    // says without holding memory for a chatty hook.
    internal const long StderrCapBytes = 64 * 1024;

    // The most stderr a run may write at all. Past StderrCapBytes the
    // pump keeps draining and keeps nothing (a repository's warnings -
    // one line per file for a CRLF conversion - can run to megabytes
    // and are no reason to refuse an answer that exited 0), and past
    // this ceiling a git that never stops writing is killed as a
    // breach.
    private const long StderrCeilingBytes = 64L * 1024 * 1024;

    // Content is decoded strictly, so bytes that are not UTF-8 are a
    // refused read (GitReadException), never a silent replacement.
    private static readonly UTF8Encoding _strictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    internal static async Task<string> RunTextAsync(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        long maxOutputBytes,
        TimeSpan? deadline,
        CancellationToken ct)
    {
        byte[] output = await RunBytesAsync(
            repositoryRoot, arguments, maxOutputBytes, deadline, ct).ConfigureAwait(false);
        try
        {
            return _strictUtf8.GetString(output);
        }
        catch (DecoderFallbackException ex)
        {
            throw new GitReadException(
                GitReadBreachKind.ReadFailure,
                $"{CommandText(arguments)}: output is not valid UTF-8 (UTF-16 or another encoding is not read)", ex);
        }
    }

    // One git run, whole or not at all: a start that fails, a breach of
    // the deadline or a cap, a pump that fails or a non-zero exit is
    // GitReadException - the only way out with bytes is an exit 0 whose
    // output stayed inside its cap. Every failure the runner raises
    // carries the kind of the breach (GitReadBreachKind), so a caller
    // that words it its own way reads the kind and not the message. The
    // caller's token is checked before anything starts (M3), and the
    // collection itself runs on the thread pool (its waits are the
    // synchronous shape DotnetListing uses), so the caller's own thread
    // is never blocked; anything it throws besides GitReadException and
    // a cancellation is wrapped the same way, so a caller never sees a
    // raw failure of the machinery.
    internal static async Task<byte[]> RunBytesAsync(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        long maxOutputBytes,
        TimeSpan? deadline,
        CancellationToken ct)
    {
        GitRun run = await RunAsync(
            repositoryRoot, arguments, new GitRunOptions(maxOutputBytes, deadline), ct).ConfigureAwait(false);
        ThrowIfExitFailed(run, CommandText(arguments));
        return run.Output.ToArray();
    }

    // The same bounded run for a caller that reads the exit code itself
    // (git config exits 1 for "no match", cat-file exits 128 for a
    // missing path): every guarantee of RunBytesAsync holds - the
    // deadline, the caps, the tree kill, the fail-closed
    // GitReadException - except the refusal of a non-zero exit, which
    // the caller judges on the returned code. The options carry the
    // extra environment and `-c` pairs of one call (GitChanges'
    // temp index) as typed words; the git of the run is the runner's
    // own, resolved for every start (ResolveTrusted below), never a
    // path of a caller's.
    public static async Task<GitRun> RunAsync(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        GitRunOptions options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxOutputBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxOutputBytes, "the output cap must be positive");
        }

        TimeSpan limit = options.Deadline ?? _defaultDeadline;
        if (limit <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), limit, "the deadline must be positive");
        }

        // The caller's own words are the gate's own: the environment
        // names are the allowlist's (GitEnvAllowlist), and a name that
        // is not on it is refused by name here, before a git starts and
        // before the run's own refusal can hide it.
        EnsureAllowedEnvironment(options);
        EnsureConfigKeys(options);

        string command = CommandText(arguments);
        try
        {
            ct.ThrowIfCancellationRequested();
            return await RunGuardedAsync(repositoryRoot, arguments, options, limit, command, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (GitReadException or OperationCanceledException))
        {
            throw new GitReadException(
                GitReadBreachKind.ReadFailure,
                $"{command}: could not be read: {Sanitized(ex.Message)}", ex);
        }
    }

    // What one bounded run answers: the exit code and both streams
    // as the bytes git wrote them - stdout whole inside its cap, stderr
    // its first StderrCapBytes bytes (ErrorTruncated: there was more).
    //
    // Public (#1246): the answer is what the callers outside this
    // assembly read, so the bytes are handed out as spans - a public
    // property that returns an array is a property a caller can write
    // through, and a span of the runner's own bytes is no copy at all.
    // The bytes themselves stay with the callers inside this assembly.
    public sealed record GitRun
    {
        private readonly BoundedChildCore.ChildRun? _childRun;

        internal GitRun(int exitCode, ReadOnlyMemory<byte> output, ReadOnlyMemory<byte> errorOutput, bool errorTruncated, BoundedChildCore.ChildRun? childRun = null)
        {
            ExitCode = exitCode;
            Output = output;
            ErrorOutput = errorOutput;
            ErrorTruncated = errorTruncated;
            _childRun = childRun;

            // The stderr of the run as a report may carry it, computed
            // once here (m6): every report of this run shows the same
            // text, and no report computes it again.
            SanitisedError = SanitisedText(errorOutput.Span, errorTruncated);
        }

        // The escaped stderr and the note of the cap that cut it
        // (#1246 item 1): a cut by either cap carries a note - the
        // runner's cap of the bytes (the note of TruncationNote, which
        // names the bytes) or, when the bytes were whole, the cap of the
        // escaped text (GitStderrSanitiser), whose note names the
        // characters - so a report never shows a part as the whole.
        // The repository-root probe shows its refusal by the same rule
        // (GitRepositoryRoot.FailedRun).
        internal static string SanitisedText(ReadOnlySpan<byte> errorOutput, bool errorTruncated)
        {
            string text = GitStderrSanitiser.Sanitise(errorOutput, out bool cut);
            if (errorTruncated)
            {
                return text + BytesNote;
            }

            return cut ? text + EscapedNote : text;
        }

        // The note of the runner's cap of the bytes: it kept only the
        // first StderrCapBytes bytes of what git wrote.
        private static string BytesNote
            => string.Create(CultureInfo.InvariantCulture, $"\n[stderr truncated at {StderrCapBytes} bytes]");

        // The note of the cap of the escaped text: the bytes were whole,
        // but their escaped text ran past the cap of the sanitiser.
        private static string EscapedNote
        {
            get
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"\n[stderr truncated at {GitStderrSanitiser.EscapedCapCharacters} characters]");
            }
        }

        public int ExitCode { get; }

        public bool ErrorTruncated { get; }

        // The stderr of the run, as a report may carry it: the text
        // git wrote, escaped by the one sanitiser of a git's stderr
        // (GitStderrSanitiser - a control character, a backtick and a
        // backslash are written in their escaped form, so the
        // repository cannot forge a line, an escape or a code span in
        // the report), and the runner's note behind it when the runner
        // kept only a part of what git wrote, so a reader of the
        // report knows the text is a part of the answer and not the
        // answer.
        //
        // Public (#1246): the report sites are outside this assembly
        // (the catalog's corpus fetch, the deps runner, the docs
        // client), and they read this text and not the raw bytes.
        public string SanitisedError { get; }

        // What a message appends to the stderr it shows when the run
        // wrote more than the runner keeps.
        public string TruncationNote => ErrorTruncated ? BytesNote : string.Empty;

        // The bytes of the stdout, as a caller outside this assembly
        // reads them: a span of the runner's own bytes, never a copy.
        public ReadOnlySpan<byte> OutputBytes() => Output.Span;

        // The bytes of the stderr, as a caller outside this assembly reads
        // them: a span of the runner's own bytes, never a copy.
        public ReadOnlySpan<byte> ErrorBytes() => ErrorOutput.Span;

        // The bytes of the stdout, as a memory: the runner's own bytes
        // with their length. The collector keeps them in one buffer and
        // hands them out as they are, so a caller that reads them where
        // they are copies nothing, and a caller that wants an array of
        // its own copies them once (the docs client's RunBytesAsync).
        //
        // Public (#1246): the callers outside this assembly read the
        // answer of a run that is not text - the docs client's batch of
        // `cat-file --batch` parses the answers of the batch out of
        // these bytes.
        public ReadOnlyMemory<byte> OutputMemory => Output;

        // The bytes of the stdout as one memory of the buffer the
        // collector grew the answer in and the answer's own length,
        // handed over where they lie - no copy of them (#1246, m9): the
        // buffer can be larger than the answer, so the memory names the
        // answer's exact length however much room the buffer holds
        // behind it. Single use: the buffer has one owner, and a second
        // take throws instead of handing the same memory to a second
        // owner. After the take the run's own output views must not be
        // read: the buffer belongs to the caller that took it. Public
        // for the caller outside this assembly that reads the whole
        // answer without copying it (the docs client's RunBytesAsync).
        public ReadOnlyMemory<byte> TakeOutputMemory()
        {
            return _childRun is { } child
                ? child.TakeOutput()
                : throw new InvalidOperationException("the run has no output buffer to take");
        }

        // The streams as the callers inside this assembly read them: the
        // bytes themselves, so a read that hands its bytes over (a blob)
        // does not copy them.
        internal ReadOnlyMemory<byte> Output { get; }

        internal ReadOnlyMemory<byte> ErrorOutput { get; }
    }

    // The knobs of one run beyond the arguments. The git of the run is
    // the runner's own: GitExecutable.ResolveTrusted resolves it for
    // every start, and no caller hands in a git path - a path resolved
    // by a caller would be a git no ownership check ever saw.
    //
    // The knobs are typed, and there are four of them: the transport
    // of the run (Transport), the `-c` settings it carries
    // (ExtraConfig), the environment words it carries
    // (ExtraEnvironment) and the repository it is pinned to
    // (PinRepositoryPath). The hook a caller used to hold (Configure)
    // is gone: it could put anything on the start - the program, the
    // PATH, the arguments - and the words of a run are these four now.
    //
    // Public (#1246): the options are how a caller outside this
    // assembly adds its own words to the start - the environment and the
    // leading `-c` pairs of its own call (the corpus fetch's GIT_DIR
    // pin, its protocol settings). The runner's own words are not
    // reachable from here: only the typed knobs that add a caller's
    // words to them are.
    public sealed record GitRunOptions(long MaxOutputBytes, TimeSpan? Deadline)
    {
        // The transport of the run: LocalOnly - the default of every
        // read - is a run that never dials, FetchAllowed is the one run
        // that may reach a remote, and it reaches it over https alone.
        public GitTransport Transport { get; init; } = GitTransport.LocalOnly;

        // The `-c` settings the run carries ahead of the subcommand, in
        // the order they are given: the key and the value of one
        // setting each, so the pair git reads is the pair the caller
        // named. A key that holds an '=' cannot be a key - git splits a
        // `-c` value at its first '=' - and is refused before the run
        // starts.
        //
        // The key is one of the keys the gate's own callers pass, or a
        // pair the shared list already sets: a key the gate never
        // names is refused by name before the run starts, so a caller
        // hears of a foreign word before a git does. A key of the
        // shared list is the gate's own word: the shared list is in
        // front of the caller's, and the last `-c` wins, so a pair
        // that changes a shared setting would undo it - and such a pair
        // is refused by name too. A pair that repeats a shared setting
        // undoes nothing and goes through.
        public IReadOnlyList<KeyValuePair<string, string>> ExtraConfig { get; init; } = [];

        // The environment words the run carries: the name and the value
        // of each. The names are the allowlist's (GitEnvAllowlist), and
        // a name that is not on it is refused by name before the run
        // starts - so a caller hears of a foreign word before a git
        // does.
        public IReadOnlyList<KeyValuePair<string, string>> ExtraEnvironment { get; init; } = [];

        // The repository the run is pinned to: the run reads this
        // repository and discovers none - no parent directory's .git,
        // no clone's config.
        public string? PinRepositoryPath { get; init; }

        // The writer of the git's stdin: the words of the call that go
        // to git as data and not as arguments - the ids of a batch of
        // `cat-file --batch` - are written by this delegate while the
        // answers come back, and the runner closes the pipe when the
        // write ends, so the git sees the end of its input and answers
        // the rest. Null for a run that has nothing to say to its git:
        // the runner closes the pipe right after the start, so the git
        // sees the end of its input at once.
        //
        // A writer that fails is a failed run: the git would wait for
        // input that never comes, so the tree is killed and the run
        // fails closed with the kind of the breach (GitReadBreachKind),
        // never with a hang.
        //
        // Public (#1246): the writer is typed - it takes the pipe to
        // write into and the token of the run, and it returns when it
        // is done. No caller hands in a start info, a program or a
        // path: the runner owns those, and the git of the run is the
        // runner's own.
        public GitStandardInputWriter? StandardInputWriter { get; init; }
    }

    // The run after its inputs hold: the start, then everything past
    // the start under one guard (M3) - after a successful Start, every
    // exit path that does not return the answer kills the tree, so a
    // git that started is never left running by a cancellation already
    // fired, a Task.Run that never ran, a failure out of the
    // collection or a failure out of the stdin close. The guard is the
    // bounded core's (BoundedChildCore): it holds it for every child
    // the gate starts, and not for git alone.
    private static async Task<GitRun> RunGuardedAsync(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        GitRunOptions options,
        TimeSpan limit,
        string command,
        CancellationToken ct)
    {
        ProcessStartInfo startInfo = CreateStartInfo(repositoryRoot, arguments, command, options);

        // The caps of the git runner: the stdout inside the caller's
        // cap, the stderr kept to its first 64 KiB and drained up to
        // 64 MiB - a repository's warnings are no reason to refuse an
        // answer that exited 0, and a git that never stops writing is
        // killed as a breach.
        BoundedChildCore.ChildRunOptions childOptions = new(
            startInfo,
            command,
            "git",
            options.MaxOutputBytes,
            StderrCapBytes,
            StderrCeilingBytes,
            limit)
        {
            StandardInputWriter = options.StandardInputWriter,
        };

        BoundedChildCore.ChildRun run = await BoundedChildCore.RunAsync(childOptions, ct).ConfigureAwait(false);
        if (run.Failure is { } failure)
        {
            GitReadBreachKind kind = BreachKind(failure.Kind);
            throw failure.Error is null
                ? new GitReadException(kind, failure.Message)
                : new GitReadException(kind, failure.Message, failure.Error);
        }

        return new GitRun(run.ExitCode, run.Output, run.ErrorOutput, run.ErrorTruncated, run);
    }

    // The breach of a failure of the core as the kind of this runner:
    // the two name the same breaches - a start that failed, a
    // deadline that passed, a cap that was crossed, a read that
    // failed - and the mapping keeps them in step (a kind the core
    // adds without a name here falls through to the read failure, the
    // one that says the answer could not be read). The output that did
    // not close is the deadline that passed: the child was gone, but
    // its output stayed open until the deadline was over. The write of
    // the input that failed is the read that failed: the pipe broke
    // under the write, and the answer of the run never came.
    private static GitReadBreachKind BreachKind(BoundedChildCore.ChildFailureKind kind)
    {
        return kind switch
        {
            BoundedChildCore.ChildFailureKind.StartFailed => GitReadBreachKind.StartFailure,
            BoundedChildCore.ChildFailureKind.InputCloseFailed => GitReadBreachKind.StartFailure,
            BoundedChildCore.ChildFailureKind.InputWriteFailed => GitReadBreachKind.ReadFailure,
            BoundedChildCore.ChildFailureKind.TimedOut => GitReadBreachKind.Timeout,
            BoundedChildCore.ChildFailureKind.OutputOverCap => GitReadBreachKind.OutputCap,
            BoundedChildCore.ChildFailureKind.ErrorOverCap => GitReadBreachKind.ErrorCap,
            BoundedChildCore.ChildFailureKind.OutputDidNotClose => GitReadBreachKind.Timeout,
            BoundedChildCore.ChildFailureKind.ReadFailed => GitReadBreachKind.ReadFailure,
            _ => GitReadBreachKind.ReadFailure,
        };
    }

    // The environment words of the run must be the allowlist's
    // (GitEnvAllowlist): a name that is not on it is refused by name,
    // and a word whose value the list fixes (GIT_CONFIG_NOSYSTEM=1) is
    // refused with any other value, here, where the other words of the
    // options are checked.
    private static void EnsureAllowedEnvironment(GitRunOptions options)
    {
        foreach (KeyValuePair<string, string> word in options.ExtraEnvironment)
        {
            GitEnvAllowlist.EnsureAllowed(word.Key, word.Value);
        }
    }

    // The `-c` settings of the run must name their key and their value
    // apart: git splits a `-c` value at its first '=', so a key that
    // holds one would be read as another key than the caller named.
    //
    // And a key of the shared settings is the gate's own word: the
    // shared list is in front of the caller's, and the last `-c` wins,
    // so a caller's pair of a shared key would undo it - the gate's own
    // guarantee (no fsmonitor, no hooks, no credential helper, no
    // transport) would be gone with one word of a caller. A pair that
    // repeats a shared setting undoes nothing - the shared list
    // already sets it - and goes through.
    //
    // And a key is one the gate's own callers pass: the list is closed
    // (EnsureAllowedKey below), so a key no caller of the runner names
    // never reaches a git.
    private static void EnsureConfigKeys(GitRunOptions options)
    {
        foreach (KeyValuePair<string, string> setting in options.ExtraConfig)
        {
            EnsureConfigKey(options, setting);
        }
    }

    // One setting of the run: a key that names no key at all is refused,
    // a key that would undo a shared setting is refused, and a key the
    // gate's own callers never pass is refused.
    private static void EnsureConfigKey(GitRunOptions options, KeyValuePair<string, string> setting)
    {
        if (setting.Key.Length is 0 || setting.Key.Contains('=', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"'{setting.Key}' is not a config key a `-c` setting can name: git splits a `-c` value at its first '='",
                nameof(options));
        }

        EnsureSharedSetting(options, setting);
        EnsureAllowedKey(options, setting);
    }

    // A setting of the shared list: the gate's own word, and a caller's
    // pair of it would undo it - the shared list is in front of the
    // caller's and the last `-c` wins.
    private static void EnsureSharedSetting(GitRunOptions options, KeyValuePair<string, string> setting)
    {
        if (!UndoesSharedSetting(setting.Key, setting.Value))
        {
            return;
        }

        throw new ArgumentException(
            $"'{setting.Key}' is a setting of the shared list of the runner: a caller's `-c` cannot undo it",
            nameof(options));
    }

    // Whether a caller's `-c` setting would undo one of the shared
    // settings: a key the shared list names, with a value of its own.
    // The transport words are the runner's own whatever their value:
    // the transport of a run is the runner's word (GitTransport), and
    // the protocol family with them.
    private static bool UndoesSharedSetting(string key, string value)
    {
        if (IsTransportWord(key))
        {
            return true;
        }

        return ChangesSharedSetting(key, value);
    }

    // A key a caller of the runner may name: one of the keys the
    // gate's own callers pass, or a pair the shared list already sets
    // (the same key with the same value, which undoes nothing). Every
    // other key is refused by name. The list is closed on purpose: a
    // deny list would let a key the gate never names through - an
    // include of a config file, a credential helper, a filter driver,
    // an insteadOf url, a safe directory, an http setting - and a
    // `-c` setting is a word of the code that calls the runner, so
    // only the words that code passes are the ones that run.
    private static void EnsureAllowedKey(GitRunOptions options, KeyValuePair<string, string> setting)
    {
        if (IsAllowedConfigKey(setting.Key) || RepeatsSharedSetting(setting.Key, setting.Value))
        {
            return;
        }

        throw new ArgumentException(
            $"'{setting.Key}' is not a key the gate's callers pass: a caller's `-c` names an allowed key only",
            nameof(options));
    }

    // The keys the gate's own callers pass today:
    // - core.hooksPath (GitChanges): the temp-index call's own empty
    //   hooks directory, so no hook of the checkout runs.
    // - core.fsmonitor (the deps runner and GitChanges): the forced
    //   pair that keeps a fsmonitor command of the checkout from
    //   running.
    // - core.splitIndex, index.sparse, core.untrackedCache (GitChanges):
    //   the temp-index call's own words.
    // - protocol.version, transfer.fsckObjects, transfer.bundleURI (the
    //   catalog's corpus fetch): the fetch's own words.
    // The filter drivers of the checkout are not among them: their
    // neutralizing pairs ride as arguments of the call itself
    // (GitFilterDrivers), not as a setting of the runner.
    private static readonly string[] _allowedConfigKeys =
    [
        GitEnvironment.HooksPathKey,
        "core.fsmonitor",
        "core.splitIndex",
        "core.untrackedCache",
        "index.sparse",
        "protocol.version",
        "transfer.bundleURI",
        "transfer.fsckObjects",
    ];

    // Whether the key is one of the keys the gate's own callers pass.
    // The section and the variable name of a git config key are read
    // without their case, so the comparison is too.
    private static bool IsAllowedConfigKey(string key)
    {
        ConfigKey wanted = ConfigKey.Parse(key);
        foreach (string allowed in _allowedConfigKeys)
        {
            if (wanted.IsSameKey(ConfigKey.Parse(allowed)))
            {
                return true;
            }
        }

        return false;
    }

    // Whether the pair repeats a pair the shared list sets: the same
    // key with the same value. A repeat undoes nothing - the shared
    // list sets it already - and the runner keeps one copy of a pair it
    // has.
    private static bool RepeatsSharedSetting(string key, string value)
    {
        ConfigKey wanted = ConfigKey.Parse(key);
        foreach (KeyValuePair<string, string> shared in GitEnvironment.SharedSettingPairs)
        {
            if (wanted.IsSameKey(ConfigKey.Parse(shared.Key))
                && string.Equals(shared.Value, value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // Whether the caller's pair is a shared setting with a value of its
    // own: the shared list is in front of the caller's, and the last
    // `-c` wins, so a pair that changes a shared setting undoes it. A
    // pair that repeats the shared one undoes nothing - the shared
    // list sets it already, and the runner keeps one copy of a pair it
    // has.
    private static bool ChangesSharedSetting(string key, string value)
    {
        ConfigKey wanted = ConfigKey.Parse(key);
        foreach (KeyValuePair<string, string> shared in GitEnvironment.SharedSettingPairs)
        {
            if (wanted.IsSameKey(ConfigKey.Parse(shared.Key))
                && !string.Equals(shared.Value, value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The transport words: the transport of a run is the runner's own
    // (GitTransport), and the protocol family with it - protocol.allow
    // and every protocol.<name>.allow of it, since a caller's own
    // protocol.<name>.allow re-allows a transport the shared list
    // closed.
    private static bool IsTransportWord(string key)
    {
        return key.StartsWith("protocol.", StringComparison.OrdinalIgnoreCase)
            && key.EndsWith(".allow", StringComparison.OrdinalIgnoreCase);
    }

    // One git config key, as git reads it: the section, the subsection
    // (the middle part of a key that holds one) and the variable name.
    // Git reads the section and the variable name without their case
    // and the subsection with it, so two keys are the same key when
    // they say that.
    private readonly record struct ConfigKey(string Section, string Subsection, string Variable)
    {
        internal static ConfigKey Parse(string key)
        {
            int first = key.AsSpan().IndexOf('.');
            if (first < 0)
            {
                return new ConfigKey(key, string.Empty, string.Empty);
            }

            int last = key.AsSpan().LastIndexOf('.');
            return last == first
                ? new ConfigKey(key[..first], string.Empty, key[(first + 1)..])
                : new ConfigKey(key[..first], key[(first + 1)..last], key[(last + 1)..]);
        }

        internal bool IsSameKey(ConfigKey other)
        {
            return string.Equals(Section, other.Section, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Subsection, other.Subsection, StringComparison.Ordinal)
                && string.Equals(Variable, other.Variable, StringComparison.OrdinalIgnoreCase);
        }
    }

    // The command as a failure names it: git and its arguments, joined
    // the way they ran. The arguments are the gate's own words - a ref
    // a caller passed included, which a failure should name.
    internal static string CommandText(IReadOnlyList<string> arguments) => "git " + string.Join(' ', arguments);

    // The exit failure of a run that answered: the command, the exit code
    // and the child's own (capped) stderr, `<empty>` when it said
    // nothing. The failure is the exit-code breach (GitReadBreachKind):
    // a git that answered and refused, not a git that could not answer.
    private static void ThrowIfExitFailed(GitRun run, string command)
    {
        if (run.ExitCode is 0)
        {
            return;
        }

        // Stderr reaches the message through the core's sanitiser (m7):
        // a helper or the repository influences what git prints, and
        // it must not forge lines in the gate's output. A message keeps
        // the core's own rule - at most 300 characters of it, a control
        // character as '?' - while the reports of a run show the
        // escaped text of the same stderr (GitRun.SanitisedError).
        string text = Sanitized(Encoding.UTF8.GetString(run.ErrorOutput.Span).Trim());
        string reason = text.Length is 0 ? "<empty>" : text;

        // The truncation note says the stderr shown is not all git
        // wrote - the runner kept only its first 64 KiB - so a reader
        // of the failure knows the text is a part of the answer, not
        // the answer. It is the gate's own words and rides behind the
        // sanitised stderr, so the newline it carries cannot forge a
        // line of untrusted text (m7).
        throw new GitReadException(
            GitReadBreachKind.ExitCode,
            string.Create(
                CultureInfo.InvariantCulture, $"{command} failed (exit {run.ExitCode}): {reason}{run.TruncationNote}"));
    }

    // The invocation of one read: git by its full path, resolved for
    // every start from the absolute PATH entries outside this
    // repository (GitExecutable.ResolveTrusted - the PATH rules and the
    // ownership check on the answer, so a git planted in a
    // user-writable directory of a trusted entry is refused) - a bare
    // `git` would let the platform's search pick a planted executable,
    // and no caller hands in a git path of its own - no shell, the
    // working directory the repository root, and one ArgumentList entry
    // per argument, so a value that looks like an option stays a value.
    // The environment comes from the shared pass alone: the transport
    // of the run picks which of the two it is - the local one, which
    // strips every inherited GIT_* variable, sets the gate's own (no
    // lazy fetch, no replace objects, no transport, no prompt) and
    // inserts its shared `-c` pairs plus protocol.allow=never at the
    // very front, or the fetch's, which allows https alone - and both
    // strip the inherited words before the caller's own words are set.
    // The order of the words is the one the start is built in: the
    // shared pass first (it strips the inherited words), then the
    // message locale, then the caller's `-c` settings behind the shared
    // list and ahead of the subcommand and this runner's own two `-c`
    // pairs behind them, then the repository the run is pinned to -
    // after the environment is built, so the pin is the word that stays
    // - and last the caller's own environment words, so nothing that
    // follows them can take them away. The arguments come last of all.
    private static ProcessStartInfo CreateStartInfo(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        string command,
        GitRunOptions options)
    {
        SandboxProgramResolution git = GitExecutable.ResolveTrusted(repositoryRoot);
        string gitPath = git.Path
            ?? throw new GitReadException(
                GitReadBreachKind.StartFailure,
                $"{command}: could not start git: {git.Refused ?? "git was not found on an absolute PATH entry outside the repository"}");

        ProcessStartInfo startInfo = new(gitPath)
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // The environment of the run: the shared pass, in the one of its
        // two shapes the transport of the run names. The runner takes
        // this one or the other, never both, so the pair the fetch
        // takes off (protocol.allow=never) is a word of the one method
        // that promises a start without it.
        ApplyEnvironment(startInfo, repositoryRoot, options.Transport);
        PinMessageLocale(startInfo);

        // The caller's own `-c` settings go in behind the shared list
        // and ahead of the subcommand: a `-c` on the command line wins
        // over every config file, and a pair of the caller's - behind
        // the shared list - wins over a key both name (GitChanges' own
        // core.hooksPath is such a pair).
        AddExtraConfig(startInfo, options.ExtraConfig);

        // This runner's own two `-c` pairs come after the caller's, so
        // a pair of the caller's cannot undo them (the last `-c` wins,
        // and these are the later ones).
        AddReadPairs(startInfo);

        // The repository the run is pinned to goes on the start after
        // the environment is built: the shared pass's strip would have
        // taken an inherited GIT_DIR, and the pin is the word that
        // stays.
        ApplyPin(startInfo, options.PinRepositoryPath);

        // The caller's own environment words go on the start last: the
        // shared pass has stripped the inherited words before they are
        // set, and nothing that follows them takes them away. No word
        // of a caller can take the pin either - GIT_DIR is not on the
        // allowlist (GitEnvAllowlist).
        AddExtraEnvironment(startInfo, options.ExtraEnvironment);

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    // The environment of one run: the shared pass of GitEnvironment,
    // which strips every inherited GIT_* variable and sets the gate's
    // own words - in the two shapes it has. The local one refuses
    // every transport (protocol.allow=never and an empty
    // GIT_ALLOW_PROTOCOL), the fetch's allows https alone.
    private static void ApplyEnvironment(ProcessStartInfo startInfo, string repositoryRoot, GitTransport transport)
    {
        if (transport is GitTransport.FetchAllowed)
        {
            GitEnvironment.ApplyAllowingFetch(startInfo, repositoryRoot);
            return;
        }

        GitEnvironment.Apply(startInfo, repositoryRoot);
    }

    // The caller's own `-c` settings, in the order the caller gave
    // them: behind the shared list and ahead of the subcommand, so a
    // pair of the caller's wins over a key the shared list names too.
    // The insertion is the shared one (GitEnvironment), so the shape of
    // the pair and the once-only rule are the shared ones too.
    private static void AddExtraConfig(ProcessStartInfo startInfo, IReadOnlyList<KeyValuePair<string, string>> settings)
    {
        foreach (KeyValuePair<string, string> setting in settings)
        {
            GitEnvironment.InsertSettingBehindShared(startInfo, $"{setting.Key}={setting.Value}");
        }
    }

    // The caller's own environment words: set after the shared pass,
    // so the strip of the inherited GIT_* variables cannot take them.
    // The names are the allowlist's (GitEnvAllowlist), and a name that
    // is not on it is refused before the run starts.
    private static void AddExtraEnvironment(ProcessStartInfo startInfo, IReadOnlyList<KeyValuePair<string, string>> words)
    {
        foreach (KeyValuePair<string, string> word in words)
        {
            startInfo.Environment[word.Key] = word.Value;
        }
    }

    // The repository the run is pinned to: the run reads this
    // repository and discovers none - no parent directory's .git, no
    // clone's config.
    private static void ApplyPin(ProcessStartInfo startInfo, string? pinnedRepository)
    {
        if (pinnedRepository is null)
        {
            return;
        }

        startInfo.Environment["GIT_DIR"] = pinnedRepository;
    }

    // The two `-c` pairs this runner forces beyond GitEnvironment.Apply's
    // shared list - neither a pair Apply already inserts:
    // core.untrackedCache=false - the untracked cache writes into the
    //   index.
    // core.quotePath=false - quotePath would octal-escape non-ASCII
    //   paths out of the form the readers parse.
    // Added after Apply, so its pairs stay at the very front, and
    // before the arguments, so these still precede the subcommand.
    private static readonly string[] _readPairs =
    [
        "core.untrackedCache=false",
        "core.quotePath=false",
    ];

    internal static void AddReadPairs(ProcessStartInfo startInfo)
    {
        foreach (string pair in _readPairs)
        {
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(pair);
        }
    }

    // Git's messages reach the caller as failure text, so they are
    // pinned to one language: LC_ALL=C.UTF-8, English where it is
    // installed and English again in the C it falls back to; LANGUAGE
    // is removed because gettext reads it before the locale.
    // GitEnvironment.Apply pins no locale, so the pin stays here. The
    // output encoding is untouched - the pipes are read as bytes and
    // decoded by the callers.
    internal static void PinMessageLocale(ProcessStartInfo startInfo)
    {
        startInfo.Environment["LC_ALL"] = "C.UTF-8";
        _ = startInfo.Environment.Remove("LANGUAGE");
    }

    // The kill of a run that breached - and, shared, of the batched reader's broken process and its
    // dispose (GitObjectBatch): the tree, not the process alone -
    // a git may have a child of its own holding the pipes - and a kill
    // that fails is never a second failure on top of the breach (m2):
    // not the AggregateException of a Unix tree kill that could not
    // reach one member, not a NotSupportedException of a platform
    // without the tree kill. One limit stays (m3): a grandchild that
    // outlives git is already reparented, and no kill from this dead
    // parent reaches it - the bounded join still fails the read. The
    // kill itself is the core's (BoundedChildCore), which holds it for
    // every child the gate starts.
    internal static void KillTree(Process process) => BoundedChildCore.KillTree(process);

    // The one sanitiser every untrusted text - a path git printed, a
    // record that did not parse, git's own stderr - passes through on
    // its way into a failure message (m7): a control character (C0, so
    // CR, LF and TAB, DEL and the C1 range), the line and paragraph
    // separators U+2028 and U+2029, and the bidi controls (U+200E,
    // U+200F, U+202A-U+202E, U+2066-U+2069) become '?', so a
    // repository cannot forge lines, terminal escapes or bidi tricks
    // in the gate's output, and no message carries more than 300
    // characters of it. The sanitiser itself is the core's, which
    // writes the messages of every child the gate starts.
    internal static string Sanitized(string text) => BoundedChildCore.Sanitized(text);

    // The opt-in mask of the text the sanitiser quotes (m3 of the review
    // over #1300 + #1305): a tool whose quoted text can hold its own
    // secrets - the opsec gate, whose git failures quote paths of the
    // index - binds a mask here, and the mask sees the WHOLE text before
    // the cap cuts it, so a fragment straddling the cut cannot leave its
    // head behind. Null - every tool but opsec - keeps every message
    // byte for byte as it was. Internal on the runner's public face
    // because the grant the gate already holds (InternalsVisibleTo
    // Sy11a.Opsec) is the one door the binding needs.
    internal static Func<string, string>? SanitizedMask { get; set; }

    // The escaped form of untrusted bytes a git wrote - the escape of
    // the one sanitiser of a git's stderr (GitStderrSanitiser), capped
    // at its 4 KiB of characters, and not trimmed - for a report site
    // outside this assembly that shows a part of a git's stdout, not
    // its stderr: the docs client's header of an answer in no known
    // form (#1246 item 4). `cut` says whether the cap cut it.
    public static string SanitiseUntrusted(ReadOnlySpan<byte> text, out bool cut)
        => GitStderrSanitiser.EscapeUntrusted(text, out cut);
}
