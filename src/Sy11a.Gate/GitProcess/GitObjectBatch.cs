using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Sy11a.Gate.GitProcess;

// One long-lived `git cat-file --batch` reader beside GitObjects (#934, deps E6 #1047): the head walks of
// the deps gate read a blob for every tracked project and every build file around it, and one
// `git cat-file blob` start per read costs up to a million git starts for a head at the project cap. This
// class starts ONE `--batch` process for a whole run instead: the caller writes one object id per line on
// the process's stdin and reads one answer per request off its stdout, in the order it asked - git answers
// in that order - so the walk's serial blob reads share one git. No dictionary of pending requests rides
// beside them: the calls are serial by the walks' own shape (every read is awaited before the next is
// asked), one writer, one reader, so answer n is always request n's.
//
// The process runs on the same hardening as every git a gate starts (GitEnvironment, BoundedGit): git by
// its full path resolved outside the repository, no shell, one ArgumentList entry per argument, the shared
// no-transport environment with its `-c` list ahead of the arguments, the message locale pinned, and the
// two `-c` read pairs behind them. stderr is pumped from the first moment by its own background read, so a
// chatty git cannot fill its pipe and block on it, and what git says first is kept, capped, for a failure
// message.
//
// The discipline of one request is the discipline of one bounded read. The entry is judged before git is
// asked (GitObjects' own pre-git refusals, the same words a `cat-file blob` spawn would have answered);
// the run's byte budget is taken before the request is written; and the answer is read exactly as git
// documents `--batch` (no `-z`, whose only difference is the request terminator, and the oids are hex, so
// they carry no line ending of their own): `<oid> SP <type> SP <size> LF`, then the exact `size` bytes,
// then the one LF git writes after every payload. The oid must equal the one asked, the type must be the
// blob the tree listing named, the size must be the size the listing carried. Every answer is under a
// deadline (the same generous bound a one-shot read gets), every payload byte is counted against the
// budget, and anything unexpected - an answer in no known shape, a stream that ends early, a deadline, a
// budget breach - kills the process TREE, marks the batch broken and fails the read closed as
// GitReadException: the walk refuses it and every later read the same way, never respawning git per blob,
// never resyncing a stream it can no longer trust. The one exception is a blob that is not UTF-8 (m1):
// its bytes and their trailer were read whole, so the stream is in step and the refusal is the entry's
// own - the walk turns it into one project's problem while the batch answers the next read, the same
// per-entry refusal a one-shot read answered before the batch existed.
//
// A deadline that comes as an answer lands is the one breach that does not fail the read it caught: the
// answer was read whole and judged, so it stands, and the batch breaks with the deadline's own word - the
// next read is refused by the deadline and never by a stream that ended behind it. The walk's own cancel
// is the one that does fail the read it caught: a cancel seen before the kill's end of the stream travels
// on as the cancellation it is, and a cancel seen only after it comes back as the GitReadException of the
// stream that ended - the narrow truth of a cancel that stays a cancellation only when it is seen in time.
// A refusal that is the entry's own - the decode refusal of m1 - comes back the same way: the read fails as
// the refusal it is, and the batch breaks with the word of what fired - the deadline's or the walk's own
// cancellation's, never the stream's.
//
// What the serve means is decided AFTER the kill registration is disposed, never inside it: the disposal
// waits for a running kill and after it returned no kill can start, so what is seen there is final. A
// decision made inside the registration can still be overtaken - the timer fires, the tree dies, the
// answer is handed back as if the deadline had not come, and the next read finds a stream that ended
// behind it and blames the stream for the deadline.
public sealed class GitObjectBatch : IDisposable
{
    // The command as a failure names it (BoundedGit's CommandText shape): the one invocation this class
    // runs, with the object ids on stdin, never an argument.
    private const string Command = "git cat-file --batch";

    // The word of a run that was cancelled: the walk's own cancel, named the same way wherever the batch
    // breaks on it - the read that waited and was cancelled, and the read whose answer had already landed
    // when the cancel came (that answer does not stand: the read is cancelled, not answered).
    private const string CancelledReason = "the run was cancelled";

    // How long one request gets when the caller's token never fires: one request is one bounded local read
    // (rev-parse scale or one blob under the per-blob cap), so the default deadline of BoundedGit - half a
    // minute - is generous and bounded here too. A request past it kills the tree and breaks the batch.
    private static readonly TimeSpan _defaultRequestDeadline = TimeSpan.FromSeconds(30);

    private readonly TimeSpan _requestDeadline;

    // The cap of one answer's header line: `<oid> SP blob SP <size> LF` sits under a hundred bytes, so a
    // few KiB is far past any honest answer and still bounds a broken one.
    private const int HeaderCapBytes = 4096;

    // How much of git's stderr the pump keeps: the first few KiB, what a failing git says first, for a
    // failure message - the rest is counted, not held, so no chatty git grows the batch's memory.
    private const int StderrTailBytes = 4096;

    // One pipe read: big enough that a payload fills the buffer in few awaited reads, small enough that a
    // past-the-end chunk wastes little (BoundedGit's own chunk size).
    private const int ChunkBytes = 16 * 1024;

    // The strict decode of BoundedGit: bytes that are not UTF-8 are a refused read, never a silent
    // replacement.
    private static readonly UTF8Encoding _strictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly long _maxBlobBytes;

    private readonly long _maxTotalBytes;

    private readonly Process _process;

    private readonly Stream _stdin;

    private readonly Stream _stdout;

    private readonly Stream _stderr;

    // The running stderr pump, held so it is never collected under git. It cannot fault (it records what
    // its pipe raises) and ends when the pipe ends - git's death or this batch's dispose - so no join is
    // owed it on dispose.
    private readonly Task _stderrPump;

    private Exception? _stderrFailure;

    private readonly byte[] _stderrTail = new byte[StderrTailBytes];

    private int _stderrTailLength;

    private long _stderrBytes;

    // The buffered reader over git's stdout, one chunk at a time: the header lines are read byte-wise from
    // it (one answer header is a hundred bytes), the payloads take what the chunk holds before any fresh
    // pipe read. One reader, stepped only by the request loop - no other hand touches the stream.
    private readonly byte[] _chunk = new byte[ChunkBytes];

    private int _chunked;

    private int _chunkAt;

    // The payload bytes served so far, judged against `_maxTotalBytes` before every request: the run's
    // budget, taken by the caller's cap, spent by the answers.
    private long _served;

    // The first reason the batch broke, when it did: every read after it is refused with it, fail closed,
    // and no new git is ever spawned to replace the dead one.
    private string? _broken;

    private bool _disposed;

    // One batch: the process started now, on the walk's first blob read, under the caller's two caps - the
    // per-blob cap every answer's size is judged against (`SafeXml.MaxTextLength` for the deps walk, the
    // stricter byte side of the text cap), and the total byte cap the served payload is judged against.
    // A git that cannot start is GitReadException, like any bounded read's start failure.
    public GitObjectBatch(string repositoryRoot, long maxBlobBytes, long maxTotalBytes)
        : this(repositoryRoot, maxBlobBytes, maxTotalBytes, _defaultRequestDeadline)
    {
    }

    // The same batch with a caller-chosen request deadline - the seam the tests drive the deadline
    // through. It is internal, reached by Sy11a.Gate.ProcessTests over the InternalsVisibleTo grant the
    // project file already gives it (the same route as the SandboxProgramTrust seam, #995); no production
    // caller picks the bound, and the check below keeps even a test's deadline a real one.
    internal GitObjectBatch(string repositoryRoot, long maxBlobBytes, long maxTotalBytes, TimeSpan requestDeadline)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        // Every non-positive value - Timeout.InfiniteTimeSpan (-1 ms) and every negative with it - is
        // refused: a deadline that turns the hang bound off is not a knob of gate code. How generous the
        // bound may be stays the caller's own choice.
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(requestDeadline, TimeSpan.Zero);
        _requestDeadline = requestDeadline;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBlobBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxBlobBytes, int.MaxValue);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTotalBytes);

        _maxBlobBytes = maxBlobBytes;
        _maxTotalBytes = maxTotalBytes;

        SandboxProgramResolution git = GitExecutable.ResolveTrusted(repositoryRoot);
        string gitPath = git.Path
            ?? throw new GitReadException(
                $"{Command}: could not start git: {git.Refused ?? "git was not found on an absolute PATH entry outside the repository"}");

        ProcessStartInfo startInfo = new(gitPath)
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // The environment of every git a gate starts (#893), then the message locale and the read pairs of
        // BoundedGit's own starts, then the arguments. The oids go to git as stdin lines - data of the
        // process, never an argument of it.
        GitEnvironment.Apply(startInfo, repositoryRoot);
        BoundedGit.PinMessageLocale(startInfo);
        BoundedGit.AddReadPairs(startInfo);
        startInfo.ArgumentList.Add("cat-file");
        startInfo.ArgumentList.Add("--batch");

        _process = new Process { StartInfo = startInfo };
        Start(_process);

        // The streams are taken at once (m4): once the readers hold the BaseStreams, Process.Dispose no
        // longer closes them, so Dispose closes each itself.
        _stdin = _process.StandardInput.BaseStream;
        _stdout = _process.StandardOutput.BaseStream;
        _stderr = _process.StandardError.BaseStream;
        _stderrPump = PumpStderrAsync();
    }

    // One blob of the head as UTF-8 text - the exact contract GitObjects.ReadBlobTextAsync answers, and
    // the reason the walk above reads on unchanged: judged before git runs (the same refusals, the same
    // words), the strict decode, one leading U+FEFF gone after it (m6 + git-track M4). A refusal the entry
    // earns before the request is written - a symbolic link where a file is expected, a non-blob, an
    // oversize or unknown size - costs the batch nothing: nothing reached git, the stream stays in step,
    // and the walk reads on. The run's budget is the one pre-request refusal that ends the batch: a cap
    // the walk has passed breaks it, and every later read is refused with the same cap refusal. Everything
    // that fails inside the stream breaks the batch, and the batch never comes back - the strict decode is
    // the one exception (m1): a blob that is not UTF-8 is refused as the entry's own GitReadException, the
    // stream is still in step, and the batch reads on.
    //
    // The answer of one request, under the deadline of one request: the walk's own cancel and that
    // deadline are one token (the linked one), the deadline kills the tree behind it (m2), and the
    // answer is served whole or the read fails with the word of what happened.
    //
    // The serve happens inside the kill registration; what the serve MEANS is decided after it, with the
    // registration disposed: the disposal waits for a running kill and after it returned no kill can
    // start, so the decision is final. Deciding inside the registration leaves the race open - the timer
    // fires between the check and the disposal, the tree dies behind the answer, and the next read finds
    // a stream that ended and blames the stream for the deadline. All of that lives once, in the one
    // core both public reads share - and the decode lives inside it, in the bounded window: the deadline
    // of one request covers the decode of its answer, and a deadline that fires while the decode scans
    // the payload is a deadline like any other in the serve.
    public async Task<string> ReadBlobTextAsync(GitTreeEntry entry, CancellationToken ct)
    {
        // The read is the one core both public reads share, asked for text: the refusals
        // before git runs, the deadline, the kill, the catch arms, the decision after the
        // registration - and the strict decode inside the bounded window, so the deadline
        // covers it the way it covers every pipe read of the serve.
        Served served = await ReadBlobAsync(entry, BlobRead.Text, ct).ConfigureAwait(false);
        return served.Text ?? throw new InvalidOperationException("a text read serves text");
    }

    // One blob of the index as its raw bytes - the read the opsec gate makes (case 0013 R-003):
    // a scanned blob may be binary, and the strict decode of ReadBlobTextAsync would refuse it
    // as the entry's own failure. The read is the same core under the same deadline; the
    // payload comes back undecoded, so the caller owns the binary judgement of its own
    // content, and the budget pays the same bytes either way: they were served.
    public async Task<byte[]> ReadBlobBytesAsync(GitTreeEntry entry, CancellationToken ct)
    {
        Served served = await ReadBlobAsync(entry, BlobRead.Bytes, ct).ConfigureAwait(false);
        return served.Bytes ?? throw new InvalidOperationException("a bytes read serves bytes");
    }

    // Which answer a read wants of the one core: the bytes whole, or the text the strict
    // decode makes of them inside the same bounded window.
    private enum BlobRead
    {
        Bytes,
        Text,
    }

    // The one answer the core serves, by the mode the read named: the bytes it read whole,
    // or the text it decoded - one of the two, never both.
    private sealed record Served(byte[]? Bytes, string? Text);

    // The one core both public reads share: the entry's own refusals and the run's budget
    // before git runs, then the serve inside the kill registration - the text read's strict
    // decode with it - and the decision after the registration is disposed. Everything the
    // two public contracts answer lives once, here.
    private async Task<Served> ReadBlobAsync(GitTreeEntry entry, BlobRead read, CancellationToken ct)
    {
        // The entry's own answer and the run's budget, before the deadline's token exists: the
        // refusals come before the walk's cancel.
        EnsureBlobServable(entry);

        ct.ThrowIfCancellationRequested();
        using CancellationTokenSource bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(_requestDeadline);

        Served served;
        try
        {
            // The deadline kills the tree, not only the token (m2): the serve - and, for the
            // text read, the decode inside it - happens inside the kill registration, and
            // what it MEANS is decided after it, with the registration disposed.
            await using (bounded.Token
                .Register(static state => BoundedGit.KillTree((Process)state!), _process)
                .ConfigureAwait(false))
            {
                served = await ServeAsync(entry, read, bounded.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw Fail(DeadlineReason(entry));
        }
        catch (OperationCanceledException)
        {
            // The walk itself was cancelled: the tree dies before the cancellation travels on.
            Break(CancelledReason);
            throw;
        }
        catch (GitReadException) when (bounded.IsCancellationRequested)
        {
            // The same narrow truth of both reads: the batch ends with the word of what
            // fired, never with the stream's. The text read's decode refusal lands here
            // when the deadline fired inside the decode: the refusal stays the entry's
            // own word, and the batch breaks with the deadline's.
            Break(ct.IsCancellationRequested ? CancelledReason : DeadlineReason(entry));
            throw;
        }
        catch (Exception ex) when (ex is not GitReadException)
        {
            // Whatever else a pipe or a disposed reader raises is machinery, not an answer.
            throw Fail($"could not be read: {BoundedGit.Sanitized(ex.Message)}", ex);
        }

        // The decision, with the registration disposed: what is seen here is final.
        DecideAfterServe(bounded, entry, ct);

        return served;
    }

    // The entry's own answer and the run's budget, judged before git runs and before the deadline's
    // token exists: the refusals are the entry's own answer, and they come before the walk's cancel -
    // an entry that is refused is refused whether the walk was cancelled or not.
    //
    // The judgments of one blob read before git runs (BlobArguments', through
    // GitObjects.EnsureBlobReadable): the same refusals with the same words a `cat-file blob` spawn
    // would have answered, so the walk's problems do not change their names with the reader.
    private void EnsureBlobServable(GitTreeEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_broken is { } broken)
        {
            throw new GitReadException($"{Command} answers no further reads: {broken}");
        }

        GitObjects.EnsureBlobReadable(entry, _maxBlobBytes);
        long size = entry.Size!.Value;

        // The run's budget, taken before the request is written, from the size the tree listing carried:
        // no request is ever written for a blob the budget cannot serve whole, so a breach never reads one
        // hostile byte past the cap. The breach is the batch's end: a cap the walk has passed is not
        // renegotiated down for a later smaller blob that still fits, so it breaks the batch - the same
        // flag the stream-shape failures set - and every later read is refused with this cap refusal,
        // fail closed. The subtraction form keeps the sum from overflowing.
        //
        // The last guard inverted, so the throw ends the method (RCS1208).
        if (size <= _maxTotalBytes - _served)
        {
            return;
        }

        throw Fail(string.Create(CultureInfo.InvariantCulture,
            $"{BoundedGit.Sanitized(entry.Path)}: {size} bytes would pass the batch's cap of {_maxTotalBytes} bytes served ({_served} so far); the cap breaks the batch, fail closed"));
    }

    // What the serve means, decided after the kill registration is disposed. A deadline - or the walk's
    // own cancel - that fires as the answer lands is the batch's end and not the answer's: the tree is
    // killed behind it, and the next read would find a stream that ended and blame the stream for what
    // the deadline did. The batch breaks with the word of what happened - the deadline's own, or the
    // walk's own cancellation - so the next read is refused by the truth and never by the stream's end.
    //
    // The walk's own cancel comes first, and it is the one that does not leave the answer standing: the
    // answer that had already landed is dropped and the read is cancelled, never answered. The deadline
    // that came after the answer is the one breach that does not fail the read it caught: the answer was
    // read whole and judged, so it stands, and only the batch breaks.
    private void DecideAfterServe(CancellationTokenSource bounded, GitTreeEntry entry, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            // The walk's own cancel: the tree dies behind it, the batch breaks with the cancel's word, and
            // the cancellation travels on as the cancellation it is.
            Break(CancelledReason);
            ct.ThrowIfCancellationRequested();
        }
        else if (bounded.IsCancellationRequested)
        {
            // The deadline's own end: the answer stands, the batch breaks with the deadline's word.
            Break(DeadlineReason(entry));
        }
    }

    // One answer, written and read whole: the request on stdin, the header judged, the payload
    // bytes and their trailer read, the budget the served bytes pay - and, when the read wants
    // text, the strict decode inside the same bounded window the serve runs in. What an
    // answer means is judged above.
    private async Task<Served> ServeAsync(GitTreeEntry entry, BlobRead read, CancellationToken ct)
    {
        await WriteRequestAsync(entry.Oid, ct).ConfigureAwait(false);
        long answerSize = await ReadAnswerAsync(entry, ct).ConfigureAwait(false);
        byte[] payload = await ReadPayloadBytesAsync(entry, answerSize, ct).ConfigureAwait(false);
        _served += answerSize;

        if (read is not BlobRead.Text)
        {
            return new Served(payload, Text: null);
        }

        string text;
        try
        {
            text = _strictUtf8.GetString(payload);
        }
        catch (DecoderFallbackException ex)
        {
            // Not UTF-8 is the one refusal that stays the entry's own (m1): the payload and
            // its trailer were read whole and counted by the budget above, so the stream is
            // in step and the batch answers the next read - the same refusal a one-shot read
            // answered before the batch existed, never the batch's break. The bytes still
            // count against the budget: they were read off the pipe, so refused blobs
            // cannot carry the run's traffic past the cap uncounted.
            throw new GitReadException(
                $"{Command}: {BoundedGit.Sanitized(entry.Path)}: output is not valid UTF-8 (UTF-16 or another encoding is not read)",
                ex);
        }

        // Exactly one leading U+FEFF goes after the strict decode (m6 + git-track M4), the way
        // GitObjects answers text: a UTF-8 file may start with the byte order mark an editor wrote.
        return new Served(Bytes: null, Text: text is ['\uFEFF', ..] ? text[1..] : text);
    }

    // The end of the run's batch: the request side closes first, so a healthy git sees end-of-file and
    // exits by itself, and the tree is killed behind it - a git that would not end, or one that left a
    // child of its own holding a pipe, dies with the run (BoundedGit's kill). The pipe streams are closed
    // by the batch itself (m4), and a close that fails is never a second failure. Idempotent: the walk's
    // finally may run over a batch already broken to death.
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _stdin.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }

        BoundedGit.KillTree(_process);
        if (_stderrPump.IsFaulted)
        {
            // A fault outside the caught set is observed on the abandoning path, the way BoundedGit's
            // pump is observed: never left unobserved.
            _ = _stderrPump.Exception;
        }

        DisposeStream(_stdout);
        DisposeStream(_stderr);
        DisposeStream(_stdin);
        try
        {
            _process.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    // The start: a git that cannot be started is the failed read, not a crash of the tool (BoundedGit's
    // own shape). Nothing that can throw comes after process.Start() in here - the streams and the pump
    // are taken after the guard answers.
    private static void Start(Process process)
    {
        try
        {
            _ = process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
            or IOException or ObjectDisposedException)
        {
            throw new GitReadException($"{Command}: could not start git: {BoundedGit.Sanitized(ex.Message)}", ex);
        }
    }

    // The end of the batch, whatever the reason: the first reason is the one every later read is refused
    // by, the process TREE is killed - a git with a child of its own must not outlive the run - and the
    // read fails closed as GitReadException. Git's stderr, if it said anything, rides along: the tail the
    // pump kept, through the one sanitiser, for the repository influences what git prints.
    private GitReadException Fail(string reason, Exception? inner = null)
    {
        _broken ??= reason;
        BoundedGit.KillTree(_process);
        string message = $"{Command}: {reason}{StderrSaid()}";
        return inner is { } cause ? new GitReadException(message, cause) : new GitReadException(message);
    }

    // The batch's end without a read to fail - the walk's own cancellation (the read that waited for it,
    // and the read whose answer had already landed when it came), and the deadline that came as an
    // answer landed.
    private void Break(string reason)
    {
        _broken ??= reason;
        BoundedGit.KillTree(_process);
    }

    // The word of a request that ran past its deadline: the answer that did not come in time, named by
    // the path it was for and the seconds it was given. One word for both shapes of the deadline - the
    // read that waited and was cancelled, and the read whose answer landed as the deadline came.
    private string DeadlineReason(GitTreeEntry entry)
    {
        int seconds = (int)_requestDeadline.TotalSeconds;
        return string.Create(CultureInfo.InvariantCulture,
            $"the answer for '{BoundedGit.Sanitized(entry.Path)}' timed out after {seconds}s");
    }

    // The request of one read: the object id and one LF, on stdin, flushed - git answers while it reads,
    // and an answer is only owed once the whole line is written. `--batch` without `-z` reads one request
    // per line, and the id is hex (LsTreeEntry.IsOid), so the line can mean nothing but this one object:
    // no `-z` discipline, no quoting, no control character of a path in it. One writer: the walk writes
    // the next request only after this answer is read whole, so stdin never holds more than one line.
    private async Task WriteRequestAsync(string oid, CancellationToken ct)
    {
        byte[] line = Encoding.ASCII.GetBytes(oid + "\n");
        try
        {
            await _stdin.WriteAsync(line, ct).ConfigureAwait(false);
            await _stdin.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            throw Fail($"the request for '{oid}' could not be written: {BoundedGit.Sanitized(ex.Message)}", ex);
        }
    }

    // The header of the answer, judged: git answers `<oid> SP <type> SP <size> LF` for an object the store
    // holds and `<oid> SP missing LF` for one it lost, in the order it was asked - and this request was
    // the last one written, so its first line is this request's answer. The oid must equal the one asked,
    // the type must be the blob the tree listing named, the size must be the size the listing carried:
    // both came from the same store a moment before, and a disagreement means the repository changed
    // under the walk or the answer is not what it claims. A `missing` answer for a blob the listing
    // enumerated is a store that lost an object between its own listing and its own read - a broken
    // repository, the same failure a one-shot read answers. Any other shape breaks the batch: the one
    // thing a batch cannot do is resync a stream whose answer it did not understand, so nothing of it is
    // trusted again. The returned size is the judged entry size by this check, so the payload read can
    // never exceed what the listing and the budget already answered for.
    private async Task<long> ReadAnswerAsync(GitTreeEntry entry, CancellationToken ct)
    {
        string header = await ReadHeaderLineAsync(entry.Oid, ct).ConfigureAwait(false);
        string[] fields = header.Split(' ');
        if (fields.Length is 2 && fields[0] == entry.Oid && fields[1] is "missing")
        {
            throw Fail($"the repository holds no object for '{BoundedGit.Sanitized(entry.Path)}' ({entry.Oid}), which its own tree lists");
        }

        if (fields.Length is not 3
            || fields[0] != entry.Oid
            || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out long size))
        {
            throw Fail($"answered '{BoundedGit.Sanitized(header)}' for '{entry.Oid}', which is no answer git --batch writes");
        }

        if (fields[1] is not "blob")
        {
            throw Fail($"answered the type '{BoundedGit.Sanitized(fields[1])}' for '{entry.Oid}', which its own tree lists as a blob");
        }

        if (size != entry.Size)
        {
            throw Fail(string.Create(CultureInfo.InvariantCulture,
                $"answered {size} bytes for '{entry.Oid}', which its own tree lists as {entry.Size} bytes"));
        }

        return size;
    }

    // The payload bytes and their trailer, undecoded: the exact `size` bytes (judged by the
    // per-blob cap and the budget already), then the one LF git --batch writes after every
    // payload - the trailer is part of the record, and a stream left without it is out of step
    // for every answer that follows. The decode, when the read wants text, is ServeAsync's,
    // inside the bounded window the serve runs in.
    private async Task<byte[]> ReadPayloadBytesAsync(GitTreeEntry entry, long size, CancellationToken ct)
    {
        int payloadSize = checked((int)size);
        byte[] payload = new byte[payloadSize];
        if (!await ReadExactAsync(payload, ct).ConfigureAwait(false))
        {
            throw Fail(string.Create(CultureInfo.InvariantCulture,
                $"the batch output ended before the {size} bytes of '{entry.Oid}' were whole"));
        }

        byte[] trailer = new byte[1];
        if (!await ReadExactAsync(trailer, ct).ConfigureAwait(false) || trailer[0] is not (byte)'\n')
        {
            throw Fail($"the answer for '{entry.Oid}' did not end in the line feed git --batch writes after every payload");
        }

        return payload;
    }

    // One line of git's stdout without its LF: the header of one answer. The bytes are ASCII - hex, one
    // word, one decimal - and anything else is an answer in no shape the gate reads, which breaks the
    // batch through the caller. A line that runs past the cap, a stream that ends inside it: both answer
    // the same way.
    private async Task<string> ReadHeaderLineAsync(string oid, CancellationToken ct)
    {
        byte[] line = new byte[HeaderCapBytes];
        int length = 0;
        while (true)
        {
            int one = await ReadByteAsync(ct).ConfigureAwait(false);
            if (one is < 0)
            {
                throw Fail(length is 0
                    ? $"the batch output ended before the answer for '{oid}'"
                    : $"the batch output ended inside the answer for '{oid}'");
            }

            if (one is (byte)'\n')
            {
                return Encoding.ASCII.GetString(line, 0, length);
            }

            if (one is > 127 or 0)
            {
                throw Fail($"the answer for '{oid}' carries the byte 0x{one:X2}, which no header git --batch writes holds");
            }

            if (length >= HeaderCapBytes)
            {
                throw Fail(string.Create(CultureInfo.InvariantCulture,
                    $"the header of the answer for '{oid}' ran past {HeaderCapBytes} bytes"));
            }

            line[length++] = (byte)one;
        }
    }

    // One byte of git's stdout, from the chunk the reader holds or a fresh fill of it. Minus one is the
    // end of the stream - every caller answers it as the broken batch it is, and a genuine NUL byte is
    // never mistaken for it: it reaches the header parser and fails there as the malformed answer it is.
    // A read that fails (a pipe git's death closed, a reader disposed under it) throws, and the guard of
    // the request loop breaks the batch with it.
    private async Task<int> ReadByteAsync(CancellationToken ct)
    {
        if (_chunkAt >= _chunked)
        {
            _chunkAt = 0;
            _chunked = await _stdout.ReadAsync(_chunk, ct).ConfigureAwait(false);
            if (_chunked is 0)
            {
                return -1;
            }
        }

        return _chunk[_chunkAt++];
    }

    // The stream into the whole of the buffer, what git gives at a time - the held chunk first, then
    // direct reads into what is still wanted, so a payload never costs one pipe read per byte. False when
    // the stream ends before the buffer is full.
    private async Task<bool> ReadExactAsync(Memory<byte> target, CancellationToken ct)
    {
        int filled = 0;
        while (filled < target.Length)
        {
            int held = _chunked - _chunkAt;
            if (held > 0)
            {
                int take = Math.Min(held, target.Length - filled);
                _chunk.AsSpan(_chunkAt, take).CopyTo(target.Span[filled..]);
                _chunkAt += take;
                filled += take;
                continue;
            }

            int read = await _stdout.ReadAsync(target[filled..], ct).ConfigureAwait(false);
            if (read is 0)
            {
                return false;
            }

            filled += read;
        }

        return true;
    }

    // The background drain of git's stderr, started the moment the process is: a git that writes stderr
    // must never fill its pipe and block on it while the walk reads stdout. The pump keeps the first
    // `StderrTailBytes` bytes - what a failing git says first - counts the rest, holds none of it, and
    // never faults: what the pipe raises is recorded for the next failure message, never rethrown, for
    // nobody awaits the pump. The token is CancellationToken.None on purpose: the pump ends when the pipe
    // ends - git's death or the batch's dispose - never on the walk's cancellation, which disposes the
    // batch and with it the pump.
    private async Task PumpStderrAsync()
    {
        byte[] chunk = new byte[ChunkBytes];
        try
        {
            while (true)
            {
                int read = await _stderr.ReadAsync(chunk, CancellationToken.None).ConfigureAwait(false);
                if (read is 0)
                {
                    return;
                }

                _stderrBytes += read;
                int take = Math.Min(read, _stderrTail.Length - _stderrTailLength);
                if (take > 0)
                {
                    chunk.AsSpan(0, take).CopyTo(_stderrTail.AsSpan(_stderrTailLength));
                    _stderrTailLength += take;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException
            or InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
            // The set of what a pipe read raises (BoundedGit's pump): recorded for the next failure
            // message and answered there. A fault outside the set leaves the task faulted, and Dispose
            // observes it - a pump failure is never an unobserved exception, and never a rethrow: the
            // pump is nobody's await.
            _stderrFailure = ex;
        }
    }

    // Git's stderr as a failure message's tail, when it said anything: the first bytes the pump kept,
    // through the one sanitiser (m7), for the repository influences what git prints. More arrived than the
    // tail holds: the count says so, and nothing of the rest is shown, for none of it is held.
    private string StderrSaid()
    {
        if (_stderrTailLength is 0)
        {
            return _stderrFailure is { } failure
                ? $"; git's error output could not be read: {BoundedGit.Sanitized(failure.Message)}"
                : string.Empty;
        }

        string said = BoundedGit.Sanitized(Encoding.UTF8.GetString(_stderrTail, 0, _stderrTailLength));
        return _stderrBytes > _stderrTailLength
            ? string.Create(CultureInfo.InvariantCulture,
                $"; git said: {said} (and {_stderrBytes - _stderrTailLength} more bytes of error output, not shown)")
            : $"; git said: {said}";
    }

    // One pipe stream of the batch, closed by the batch itself (m4): a close that fails is never a second
    // failure.
    private static void DisposeStream(Stream stream)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }
}
