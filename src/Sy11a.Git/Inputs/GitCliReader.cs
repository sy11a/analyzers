using System.Globalization;
using Sy11a.Gate.Affected;

namespace Sy11a.Git.Inputs;

// The git reader of the gate: every call runs one read-only git command
// through Sy11a.Gate.Affected.GitChanges, which strips the inherited git
// environment variables so a hook's own GIT_DIR cannot redirect the call.
//
// A git that failed and a command the read-only guard refused are one
// failure of the reader: a GitReadException. The caller catches that one
// type, and the rules of the gate need not know the shared library.
//
// R-005: the gate runs no git command that writes. The command list is
// closed, and so is the option list of every command on it:
// EnsureAllowed checks the argument list before git starts, and the
// two commands the shared library runs for the file reads (`cat-file`
// and `ls-tree`) are checked there too, with the very argument lists
// the library runs. An exact `--` ends the options; the arguments after
// it are paths, as git reads them.
internal sealed class GitCliReader : IGitReader
{
    // The commands the gate may run, with the options each of them may
    // carry. Every one of them reads. An option that is not on its
    // command's list is refused before git starts, so a write option
    // (`--output`, `--upload-pack`, ...) never reaches git. The
    // `--format=` entries are matched as a prefix: the format behind them
    // is the reader's own.
    private static readonly Dictionary<string, IReadOnlyList<string>> _allowedOptions = new(StringComparer.Ordinal)
    {
        ["cat-file"] = [],
        ["diff"] = ["--name-status", "--no-renames", "-z"],
        ["for-each-ref"] = ["--contains", "--format="],
        ["log"] = ["--format=", "--reverse"],
        ["ls-tree"] = ["-r", "--name-only", "-z", "--full-tree"],
        ["merge-base"] = [],
        ["rev-parse"] = ["--verify", "--quiet", "--end-of-options", "--show-toplevel"],
        ["symbolic-ref"] = ["--quiet", "--short"],
    };

    // The global options that may stand before the command name: the
    // shared library puts `--literal-pathspecs` there (it only narrows
    // what git matches, so a path is never read as a pattern), and it is
    // the one the check allows.
    private static readonly string[] _allowedGlobalOptions = ["--literal-pathspecs"];

    // The commands the gate may run: the keys of the list above.
    internal static IReadOnlySet<string> AllowedCommands { get; } =
        new HashSet<string>(_allowedOptions.Keys, StringComparer.Ordinal);

    // The options every command may carry, for a test that reads the list.
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedOptions => _allowedOptions;

    // The refs the default base falls back to when the repository has no
    // origin/HEAD.
    private static readonly string[] _fallbackBaseRefs = ["origin/master", "origin/main"];

    // The exit code of the probes: `symbolic-ref --quiet` and
    // `rev-parse --verify --quiet` exit 1 and say nothing when the ref is
    // not there. Any other code is a git that failed (128 is "fatal": not a
    // repository, a bad object, a corrupt ref) and is not an answer.
    private const int NotThereExitCode = 1;

    // The marker RunGitAsync puts the exit code of a failing git behind.
    private const string ExitCodeMarker = " failed (exit ";

    private readonly string _repositoryRoot;

    // The test seam: the runner a test hands over to fake git. It is null
    // in production, where the reader runs git through the gate's
    // GitChanges.RunGitAsync.
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<string>>? _runGit;

    public GitCliReader(string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        _repositoryRoot = repositoryRoot;
    }

    // The test seam: the runner stands in for git, so a test can drive the
    // reader without a repository. The argument checks are the ones of the
    // public constructor.
    internal GitCliReader(
        string repositoryRoot,
        Func<IReadOnlyList<string>, CancellationToken, Task<string>> runGit)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(runGit);
        _repositoryRoot = repositoryRoot;
        _runGit = runGit;
    }

    // `rev-parse --verify` peels an annotated tag to its commit and fails
    // when the rev names nothing. The read-only guard refuses a rev that
    // starts with a dash before git starts; `--end-of-options` stays as a
    // second layer, for a git that would read such a rev as an option.
    public async Task<string> ResolveShaAsync(string rev, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rev);

        string output = await RunGitAsync(
            ["rev-parse", "--verify", "--end-of-options", rev + "^{commit}"],
            ct).ConfigureAwait(false);
        return output.Trim();
    }

    // `symbolic-ref --quiet` exits non-zero and says nothing when HEAD is
    // detached, which is the answer "no branch".
    public async Task<string?> CurrentBranchAsync(CancellationToken ct)
    {
        string? output = await TryRunGitAsync(
            ["symbolic-ref", "--quiet", "--short", "HEAD"],
            ct).ConfigureAwait(false);
        return Normalize(output);
    }

    // The default base (R-001): the remote ref of the default branch.
    // `symbolic-ref --short` names it the way the caller writes it on the
    // command line ('origin/master'). A repository without an origin/HEAD
    // falls back to the default branch's remote ref, whichever of the two
    // exists; a repository without either has no default base, and the
    // caller asks for --base.
    public async Task<string?> DefaultBaseRefAsync(CancellationToken ct)
    {
        string? originHead = await TryRunGitAsync(
            ["symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD"],
            ct).ConfigureAwait(false);
        string? shortName = Normalize(originHead);
        if (shortName is not null)
        {
            return shortName;
        }

        foreach (string candidate in _fallbackBaseRefs)
        {
            if (await ExistsAsync(candidate, ct).ConfigureAwait(false))
            {
                return candidate;
            }
        }

        return null;
    }

    // The default branch is declared when origin/HEAD is set; without it the
    // default base is only a guess.
    public async Task<bool> DefaultBaseIsDeclaredAsync(CancellationToken ct)
    {
        string? originHead = await TryRunGitAsync(
            ["symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD"],
            ct).ConfigureAwait(false);
        return Normalize(originHead) is not null;
    }

    public async Task<string> MergeBaseAsync(string a, string b, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        string output = await RunGitAsync(["merge-base", a, b], ct).ConfigureAwait(false);
        return output.Trim();
    }

    // `log --format=%H%x00%P%x00%B%x1e` prints one record per commit: the
    // sha, the parents and the raw message, separated by NULs, the record
    // ended by U+001E. `--reverse` puts the oldest commit first.
    public async Task<IReadOnlyList<GitCommit>> CommitsAsync(string baseSha, string headSha, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(baseSha);
        ArgumentNullException.ThrowIfNull(headSha);

        string output = await RunGitAsync(
            ["log", "--format=%H%x00%P%x00%B%x1e", "--reverse", baseSha + ".." + headSha],
            ct).ConfigureAwait(false);
        return ParseCommits(output);
    }

    // `diff --name-status --no-renames -z` prints one record per changed
    // path: the status letter and the path, separated by NULs. The renames
    // are split into a deletion and an addition, so every record carries
    // one path.
    public async Task<IReadOnlyList<ChangedPath>> ChangedPathsAsync(string baseSha, string headSha, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(baseSha);
        ArgumentNullException.ThrowIfNull(headSha);

        string output = await RunGitAsync(
            ["diff", "--name-status", "--no-renames", "-z", baseSha, headSha],
            ct).ConfigureAwait(false);
        return ParseChangedPaths(output);
    }

    // A commit is pushed when a remote-tracking ref holds it. The refs are
    // the local ones; the network is never asked.
    public async Task<bool> IsCommitPushedAsync(string sha, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sha);

        string output = await RunGitAsync(
            ["for-each-ref", "--contains", sha, "--format=%(refname)", "refs/remotes"],
            ct).ConfigureAwait(false);
        return !string.IsNullOrWhiteSpace(output);
    }

    // A branch is pushed when a remote-tracking ref holds it, or when it
    // has an upstream.
    public async Task<bool> IsBranchPushedAsync(string branch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(branch);

        string output = await RunGitAsync(
            ["for-each-ref", "--format=%(refname)", "refs/remotes/*/" + branch],
            ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(output))
        {
            return true;
        }

        string? upstream = await TryRunGitAsync(
            ["rev-parse", "--verify", "--quiet", branch + "@{upstream}"],
            ct).ConfigureAwait(false);
        return !string.IsNullOrWhiteSpace(upstream);
    }

    // The file at a ref, or null when the path names no file there. The
    // shared library runs `git cat-file blob <sha>:<path>`, and on a
    // failure one `git ls-tree --full-tree -z <sha> -- <path>`: both
    // argument lists are checked here, and they are the library's own
    // lists (GitChanges.CatFileBlobArguments and
    // GitChanges.LsTreePathArguments), so the check and the read cannot
    // drift apart. `cat-file` reads no pathspecs, so the object name is
    // the revision it is and needs no `--` of its own; the check stops at
    // the `--` of the ls-tree, as it does at the one of every command.
    // The global `--literal-pathspecs` the library puts before the
    // ls-tree only narrows what git matches, so the check takes it as
    // the one global option it allows.
    public async Task<string?> ReadFileAtAsync(string sha, string path, CancellationToken ct)
    {
        try
        {
            EnsureAllowed(GitChanges.CatFileBlobArguments(sha, path));
            EnsureAllowed(GitChanges.LsTreePathArguments(sha, path));
            return await GitChanges.ReadAtAsync(_repositoryRoot, sha, path, ct).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            throw new GitReadException(ex.Message, ex);
        }
        catch (GitCommandRefusedException ex)
        {
            throw new GitReadException(ex.Message, ex);
        }
    }

    // Every path tracked at a ref. The shared library runs `git ls-tree -r
    // --name-only -z <sha>`: the argument list is checked here, because
    // GitChanges.ListFilesAtAsync runs it, and it is the library's own
    // list (GitChanges.LsTreeFilesArguments), so the check and the read
    // cannot drift apart.
    public async Task<IReadOnlyList<string>> ListFilesAtAsync(string sha, CancellationToken ct)
    {
        try
        {
            EnsureAllowed(GitChanges.LsTreeFilesArguments(sha));
            return await GitChanges.ListFilesAtAsync(_repositoryRoot, sha, ct).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            throw new GitReadException(ex.Message, ex);
        }
        catch (GitCommandRefusedException ex)
        {
            throw new GitReadException(ex.Message, ex);
        }
    }

    // The command the reader runs: the argument list is checked against
    // the allow-list, and the command runs through the shared library --
    // or through the test seam, when a test handed one over.
    private async Task<string> RunGitAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        try
        {
            EnsureAllowed(arguments);
            return _runGit is { } runGit
                ? await runGit(arguments, ct).ConfigureAwait(false)
                : await GitChanges.RunGitAsync(_repositoryRoot, arguments, hint: string.Empty, tempIndex: null, ct).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            throw new GitReadException(ex.Message, ex);
        }
        catch (GitCommandRefusedException ex)
        {
            throw new GitReadException(ex.Message, ex);
        }
    }

    // The commands whose "not there" is an answer: git exits 1 and says
    // nothing, and the run turns that into an exception. The exception
    // carries the exit code in its message; only exit 1 is "not there". Any
    // other code, and a git that could not be started at all (no exit code
    // in the message), is a failure and is rethrown.
    //
    // The command runs through RunGitAsync, so that the failure is
    // wrapped like everywhere else, and the exit code is read from the
    // failure behind the wrap.
    private async Task<string?> TryRunGitAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        try
        {
            return await RunGitAsync(arguments, ct).ConfigureAwait(false);
        }
        catch (GitReadException ex) when (ex.InnerException is AffectedException inner
            && TryGetExitCode(inner, out int exitCode)
            && exitCode is NotThereExitCode)
        {
            return null;
        }
    }

    private async Task<bool> ExistsAsync(string rev, CancellationToken ct)
    {
        string? output = await TryRunGitAsync(
            ["rev-parse", "--verify", "--quiet", rev],
            ct).ConfigureAwait(false);
        return !string.IsNullOrWhiteSpace(output);
    }

    // R-005: the command list is closed, and the option list of every
    // command on it is closed too, so a write option (`--output`,
    // `--upload-pack`, ...) never reaches git. The check runs before git
    // does and stops at an exact `--`: the arguments after it are paths,
    // as git reads them. `symbolic-ref` is the one command that writes
    // when it is given a second ref, so it runs only with --quiet and one
    // ref.
    //
    // A global option may stand before the command name: the shared
    // library puts `--literal-pathspecs` there, and it only narrows what
    // git matches, so a path is never read as a pattern. It is the one
    // global option the check allows; every other one is refused like
    // every other option that is not on the command's list.
    //
    // A refusal is a GitCommandRefusedException: the reader wraps it in a
    // GitReadException, like the failure of a git, and the caller cannot
    // tell the two apart.
    internal static void EnsureAllowed(IReadOnlyList<string> arguments)
    {
        if (arguments.Count is 0)
        {
            throw new GitCommandRefusedException("a git command needs a command name");
        }

        // The command is the first argument that is not one of the global
        // options the check allows: a list of global options alone names
        // no command, and a list whose first argument is any other option
        // names a command that is not on the list.
        int commandIndex = FirstCommandIndex(arguments);
        if (commandIndex >= arguments.Count)
        {
            throw new GitCommandRefusedException("a git command needs a command name");
        }

        string command = arguments[commandIndex];
        if (!_allowedOptions.TryGetValue(command, out IReadOnlyList<string>? allowedOptions))
        {
            throw new GitCommandRefusedException(
                $"git {command} is not an allowed command: the gate runs read-only git commands only (R-005)");
        }

        for (int i = commandIndex + 1; i < arguments.Count; i++)
        {
            string argument = arguments[i];
            if (argument is "--")
            {
                break;
            }

            if (!argument.StartsWith('-', StringComparison.Ordinal))
            {
                continue;
            }

            if (!IsAllowedOption(allowedOptions, argument))
            {
                throw new GitCommandRefusedException(
                    $"git {command} {argument} is not an allowed option: the gate reads only (R-005)");
            }
        }

        if (command is not "symbolic-ref")
        {
            return;
        }

        EnsureSymbolicRefAllowed(arguments, commandIndex);
    }

    // The first argument that names the command: the global options that
    // may stand before it are skipped, and the index of the first
    // argument that is none of them is the command's.
    private static int FirstCommandIndex(IReadOnlyList<string> arguments)
    {
        int index = 0;
        while (index < arguments.Count && IsAllowedGlobalOption(arguments[index]))
        {
            index++;
        }

        return index;
    }

    // The global options the check allows before the command name: the
    // one the shared library puts there.
    private static bool IsAllowedGlobalOption(string argument)
    {
        foreach (string allowed in _allowedGlobalOptions)
        {
            if (string.Equals(allowed, argument, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // An option is on the list when it is one of the command's options, or
    // when it starts with one of them that ends in an '=' (the `--format=…`
    // family, whose format is the reader's own).
    private static bool IsAllowedOption(IReadOnlyList<string> allowedOptions, string argument)
    {
        foreach (string allowed in allowedOptions)
        {
            if (string.Equals(allowed, argument, StringComparison.Ordinal))
            {
                return true;
            }

            if (allowed.EndsWith('=', StringComparison.Ordinal) && argument.StartsWith(allowed, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void EnsureSymbolicRefAllowed(IReadOnlyList<string> arguments, int commandIndex)
    {
        bool quiet = false;
        string? reference = null;
        for (int i = commandIndex + 1; i < arguments.Count; i++)
        {
            string argument = arguments[i];
            if (argument is "--quiet")
            {
                quiet = true;
                continue;
            }

            if (argument is "--short")
            {
                continue;
            }

            if (argument.StartsWith('-', StringComparison.Ordinal))
            {
                throw new GitCommandRefusedException(
                    $"git symbolic-ref {argument} is not an allowed option: the gate reads refs only (R-005)");
            }

            if (reference is not null)
            {
                throw new GitCommandRefusedException(
                    "git symbolic-ref takes one ref: a second one would write (R-005)");
            }

            reference = argument;
        }

        if (quiet && reference is not null)
        {
            return;
        }

        throw new GitCommandRefusedException(
            "git symbolic-ref runs with --quiet and exactly one ref only (R-005)");
    }

    // One record per commit: the sha, the parents and the message. Git
    // prints a newline between two records, and the one that opens a
    // record is dropped. The message keeps the newlines it holds; the one
    // at its end is the line break git stores, not part of the text.
    private static IReadOnlyList<GitCommit> ParseCommits(string output)
    {
        List<GitCommit> commits = [];
        foreach (string chunk in output.Split(RecordSeparator))
        {
            string record = chunk.StartsWith('\n', StringComparison.Ordinal) ? chunk[1..] : chunk;
            if (record.Length is 0)
            {
                continue;
            }

            string[] fields = record.Split('\0');
            if (fields.Length < 3)
            {
                throw new InvalidOperationException(
                    "git log printed a record the reader does not understand");
            }

            IReadOnlyList<string> parents = [.. fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)];
            commits.Add(new GitCommit(fields[0], parents, fields[2].TrimEnd('\r', '\n')));
        }

        return commits;
    }

    // One record per changed path: the status letter and the path. The
    // status and the path are separated by a NUL; a git that separates
    // them by a tab instead is read as well. A rename or a copy would
    // print two paths, and the second one is read so that it cannot be
    // read as a path of its own.
    private static IReadOnlyList<ChangedPath> ParseChangedPaths(string output)
    {
        List<ChangedPath> paths = [];
        string[] fields = output.Split('\0');
        int index = 0;
        while (index < fields.Length)
        {
            string statusField = fields[index];
            index++;
            if (statusField.Length is 0)
            {
                continue;
            }

            string statusText;
            string? path = null;
            int tab = statusField.IndexOf('\t', StringComparison.Ordinal);
            if (tab >= 0)
            {
                statusText = statusField[..tab];
                path = statusField[(tab + 1)..];
            }
            else
            {
                statusText = statusField;
            }

            if (statusText.Length is 0)
            {
                continue;
            }

            if (path is null)
            {
                if (index >= fields.Length)
                {
                    break;
                }

                path = fields[index];
                index++;
                if ((statusText[0] is 'R' or 'C') && index < fields.Length)
                {
                    path = fields[index];
                    index++;
                }
            }

            paths.Add(new ChangedPath(NormalizePath(path), statusText[0]));
        }

        return paths;
    }

    private static string? Normalize(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        return output.Trim();
    }

    // The paths git prints are repository-relative and use '/' as the
    // separator, whatever the platform's own separator is.
    private static string NormalizePath(string path) => path.Replace('\\', '/');

    // The shared library reports a failing git through an AffectedException
    // whose message is "git <arguments> failed (exit <code>): <stderr>".
    // The exit code is what the probes need; a git that could not be
    // started has no exit code in the message and is not one of them.
    private static bool TryGetExitCode(AffectedException exception, out int exitCode)
    {
        exitCode = 0;
        string message = exception.Message;
        int start = message.IndexOf(ExitCodeMarker, StringComparison.Ordinal);
        if (start < 0)
        {
            return false;
        }

        start += ExitCodeMarker.Length;
        int end = message.IndexOf(')', start, StringComparison.Ordinal);
        if (end < 0)
        {
            return false;
        }

        return int.TryParse(
            message.AsSpan(start, end - start),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out exitCode);
    }

    // The end of a commit record: the field separator git's format puts
    // between two records.
    private const char RecordSeparator = '\u001e';
}
