using System.Globalization;
using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Docs.Repository;

// The git client of the repository view (case 0009 R-005, R-130): the modes,
// the objects and the index come from the git CLI, never from LibGit2Sharp.
// Every call passes its arguments one by one through the ArgumentList, so a
// path with a space, a quote or a dash cannot become a second argument or a
// switch of its own.
//
// The calls read only: `rev-parse`, `ls-files` and `cat-file` write nothing
// into the repository.
//
// Every call runs on the gate's own bounded runner (BoundedGit, #1246): the
// git of the run is the runner's own (its full path, resolved with the
// ownership check), the run is under the runner's deadline and its caps,
// both pipes are pumped while git runs, and a git that runs long or answers
// large is killed with its tree and refused. The batch of `cat-file --batch`
// is a conversation - the ids go to git while its answers come back - and
// it rides the runner too: the ids go to git through the runner's typed
// writer of the stdin, and the runner drains the answers beside that write.
internal sealed class GitCli
{
    private readonly string _workingDirectory;

    // The clock of the deadline of a whole read of blobs (#1246 item 5):
    // the system's, or a test's own.
    private readonly TimeProvider _time;

    // The cap of the other calls of this client (#1246): the listing of
    // the index (a record per tracked file) or the blob of one tracked
    // file. Half a gigabyte is above both of any real repository, and a
    // git that answers with more is refused instead of filling the
    // memory of the run. The batch read below has its own per-run caps.
    private const long MaxOutputBytes = 512L * 1024 * 1024;

    // The bound of one group of the batch read (#781): the size and the
    // answer overhead of every blob in a group sum to at most it. A
    // single id is always a group of its own, however large. One group
    // therefore collects at most GroupBytes, or one blob of at most
    // maxBytes plus its overhead. The output cap of the group's run is
    // that sum, and the runner enforces it.
    //
    // The bound is of the COLLECTED bytes (#1246 item 8): the runner
    // collects the stdout of a run in a buffer that doubles as it grows,
    // so while a group of GroupBytes is collected the buffer can hold
    // about twice that for a moment. And the bound of a group of a
    // single id is the caller's maxBytes plus the overhead, not
    // GroupBytes: the docs gate's link read passes 4096 today
    // (RepositorySnapshot.MaxLinkTargetBytes), so such a group is far
    // smaller - a caller that passes a larger maxBytes raises it.
    private const long GroupBytes = 4L * 1024 * 1024;

    // The deadline of one whole read of blobs (#1246 item 5): the size
    // check and every group share it, so N groups cannot take N times
    // the deadline of a run. Each run gets what is left of it, and at
    // most the runner's own half a minute (RunDeadline); a read whose
    // budget ran out is the typed timeout before the next run starts.
    private static readonly TimeSpan _readDeadline = TimeSpan.FromSeconds(60);

    // The deadline of one run of the read: the runner's own default.
    private static readonly TimeSpan _runDeadline = TimeSpan.FromSeconds(30);

    // The most bytes of an answer's header a failure message shows: the
    // header is git's stdout, the repository's text, so it is cut here
    // and escaped (#1246 item 4) - a real header is under 100 bytes.
    private const int ShownHeaderBytes = 200;

    // The most characters of an object id a failure message shows: a full
    // id is 40 (SHA-1) or 64 (SHA-256) hexadecimal digits.
    private const int ShownIdCharacters = 64;

    // The bytes one answer costs beside the bytes of its blob: an id
    // of up to 64 hexadecimal characters, the type, the size and the
    // separators of the answer, and the newline after the blob.
    private const long AnswerOverheadBytes = 128;

    // The two calls of the batch read: the check of the sizes of the
    // objects and the batch of their bytes. The arguments of a call are
    // its own words, one by one.
    private static readonly IReadOnlyList<string> _checkArguments = ["cat-file", "--batch-check"];
    private static readonly IReadOnlyList<string> _batchArguments = ["cat-file", "--batch"];

    public GitCli(string workingDirectory)
        : this(workingDirectory, TimeProvider.System)
    {
    }

    // The client with the clock of its deadlines named: a test's own
    // clock drives the deadline of a whole read of blobs.
    internal GitCli(string workingDirectory, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(workingDirectory);
        ArgumentNullException.ThrowIfNull(time);
        _workingDirectory = workingDirectory;
        _time = time;
    }

    // The stdout of the call as text: UTF-8, without a byte order mark.
    public async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        ReadOnlyMemory<byte> stdout = await RunBytesAsync(arguments, ct).ConfigureAwait(false);
        return DecodeUtf8(stdout);
    }

    // The stdout of the call as the bytes git wrote - the memory of the
    // buffer the runner collected them in and the answer's own length:
    // the raw content of a blob, before it is read as text.
    //
    // The call runs on the gate's own bounded runner (BoundedGit, #1246):
    // the git of the run is the runner's own (its full path, resolved with
    // the ownership check), the run is under the runner's deadline and
    // its caps, both pipes are pumped while git runs, and a git that
    // runs long or answers large is killed with its tree and refused.
    //
    // The answer is read as a run and the exit judged here, and not
    // through the runner's own bytes entry: that entry refuses a
    // non-zero exit with a message, and the failure of this class
    // carries the exit code of git and what it wrote to stderr - the
    // contract its callers read (#1005).
    public async Task<ReadOnlyMemory<byte>> RunBytesAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        EnsureStartable(arguments);

        BoundedGit.GitRun run;
        try
        {
            // The deadline is the runner's own (half a minute): the reads
            // here are local - the listing of an index, the blob of a
            // file - and a git that answers no longer than that is a git
            // that does not answer.
            run = await BoundedGit.RunAsync(
                _workingDirectory,
                arguments,
                new BoundedGit.GitRunOptions(MaxOutputBytes, Deadline: null),
                ct).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            // The runner's own refusal - a git that could not start, a
            // deadline or a cap breached, a read that failed - is the
            // failure of this call. The kind of the refusal rides on it
            // (the runner's own typed kind), so a caller knows what
            // happened without reading the message; the reason is the
            // runner's message without the command it names, because the
            // message of this class names the command too.
            throw new GitCliException(arguments, ex.Kind, Reason(ex.Message, arguments), ex);
        }

        if (run.ExitCode is not 0)
        {
            // The stderr of the run, as the failure carries it: the
            // run's own sanitised text (m6) - every control character,
            // backtick and backslash of git's own text escaped, so the
            // repository cannot forge a line of the failure - and the
            // runner's note behind it, when the runner kept only a part
            // of what git wrote.
            throw new GitCliException(arguments, run.ExitCode, run.SanitisedError);
        }

        // The answer as the memory of the buffer and the answer's own
        // length (#1246, m9): the buffer is taken where the bytes lie
        // and handed over whole - no copy of them, whatever room the
        // runner's growing buffer holds behind the answer. That room is
        // the one cost of the take: the memory keeps the whole grown
        // buffer alive - the stream doubled as it grew, so up to about
        // twice the blob - for as long as the caller holds it, which
        // the callers here (reads that are done with the bytes when
        // they are done) accept; a future cache of these blobs must
        // copy them (ToArray) before it stores them. The take is single
        // use: the buffer has one owner, and a second take throws.
        return run.TakeOutputMemory();
    }

    // The blobs of the object ids, read from `git cat-file` in two steps
    // (#781, #1246): the sizes of the objects first, the bytes of the
    // blobs that are kept second. The ids go to git as lines of stdin —
    // data of the call, never an argument of it — and the answers come
    // back on stdout, one per id, in the order the ids were written.
    //
    // The first step is `cat-file --batch-check`: one line per id, with
    // the type and the size of the object and no bytes of it at all. It
    // is requested in chunks of at most 32,768 ids, in order, and the
    // answers of the chunks are read in that order. Each check run has
    // an output cap of ids x AnswerOverheadBytes, so it collects at most
    // four mebibytes, and the runner enforces that cap.
    // The second step is `cat-file --batch`: the ids that are kept — the
    // blobs of at most `maxBytes` — and nothing else, in groups whose
    // sizes and answer overheads stay at or under four mebibytes, one
    // bounded run per group. A single id is always a group of its own.
    //
    // The per-run caps enforce the real bounds: one group run collects
    // at most GroupBytes, or one blob of at most maxBytes plus its
    // overhead, and one check run collects at most four mebibytes.
    //
    // The whole call runs under one deadline (#1246 item 5): the check
    // and every group share it, each run gets what is left of it, and a
    // call that runs out fails with the typed timeout. A batch answer
    // that is not the blob of the size its check named - an object that
    // changed between the two calls, or a git that lies - is refused
    // (item 6), and so is a byte after the last answer.
    //
    // The two steps are what keeps an oversized blob out of the memory
    // of the call (#781): a blob above `maxBytes` is never asked for its
    // bytes at all, so it is never held, and the bytes of a group are
    // read and decoded before the next group is asked for, so the call
    // never holds the bytes of two groups and never reads past a bound
    // of the caller. The runner of the gate collects the whole stdout of
    // a run in one buffer and hands it out where it lies, so the bytes
    // of a group are held for as long as the group is read and no
    // longer.
    //
    // The decoded blob of the id at i, or null there when the object is
    // no blob or the blob is above `maxBytes`. An id the repository
    // holds no object for is an object the index names and the
    // repository lost — a broken repository — and the call fails with
    // the GitCliException every other call throws on a git failure.
    //
    // Every blob the call keeps is decoded by `decode` the moment it is
    // read, and its bytes are dropped right after (#781): no array of a
    // kept blob is held next to the decoded texts, so the memory the
    // call holds is the texts alone. What the decode throws — a caller
    // that bounds the bytes of the blobs it keeps among them, which
    // throws the failure of the bound it keeps — ends the call: the
    // failure of the caller travels on.
    public async Task<IReadOnlyList<string?>> ReadBlobsAsync(
        IReadOnlyList<string> objectIds,
        int maxBytes,
        Func<byte[], string> decode,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(objectIds);
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);

        if (objectIds.Count is 0)
        {
            return [];
        }

        // The one deadline of the whole call (#1246 item 5): the size
        // check and every group share it.
        ReadDeadline deadline = new(_time, _readDeadline);

        // The first step: the type and the size of every object, and no
        // bytes of any of them. The answers of the check are parsed out
        // of the bytes the runner collected: the runner keeps them in
        // one buffer and hands them out as they are, so they are read
        // where they lie.
        long[] sizes = await ReadObjectSizesAsync(objectIds, maxBytes, deadline, ct).ConfigureAwait(false);

        // The second step: the bytes of the blobs that are kept, in
        // groups, and the answers of a group read before the next group
        // is asked for. The answer of the call keeps the order and the
        // length of the ids.
        string?[] blobs = new string?[objectIds.Count];
        await ReadKeptBlobsAsync(objectIds, sizes, decode, blobs, deadline, ct).ConfigureAwait(false);
        return blobs;
    }

    // The bytes of git's stdout as text. Git writes UTF-8; a byte order
    // mark is not part of the text and is dropped, the way a file reader
    // drops it - the one decode of a git's bytes (GitOutputText.Decode)
    // spells the rule.
    public static string DecodeUtf8(ReadOnlyMemory<byte> bytes)
        => GitOutputText.Decode(bytes.Span);

    // A call can only start a git in a directory that is there: a start
    // directory that is not on the disk is the failure of the start of the
    // process, and the runner refuses it in its own words ("could not
    // start git"). The wording of this class is the one its callers read
    // (#1005), so it is named here, before the run.
    private void EnsureStartable(IReadOnlyList<string> arguments)
    {
        if (Directory.Exists(_workingDirectory))
        {
            return;
        }

        throw new GitCliException(
            arguments,
            GitReadBreachKind.StartFailure,
            "git could not be started: the working directory '" + _workingDirectory + "' does not exist.");
    }

    // The reason of a refusal of the runner, without the command it names:
    // the runner's message begins with the command it ran ("git <args>:
    // <reason>"), and the message of this class names the command too, so
    // only the reason is carried here.
    private static string Reason(string message, IReadOnlyList<string> arguments)
    {
        string command = "git " + string.Join(' ', arguments);
        return message.StartsWith(command, StringComparison.Ordinal)
            ? message[command.Length..].TrimStart(' ', ':')
            : message;
    }

    // One bounded run of a batch of `git cat-file`: the run of the
    // gate's own bounded runner (#1246, m8), the ids of the batch on
    // its stdin through the runner's typed writer of the stdin, and the
    // answer of the run read where the runner keeps it - the runner
    // collects the whole stdout of the run in one buffer and hands it
    // out as it is. The output cap is the caller's: the sum of a
    // group's answers for a batch read, or ids x AnswerOverheadBytes
    // for a check run. A refusal of the runner and an exit code that is
    // not zero are the failures of this client, as they are for every
    // other call of it.
    private async Task<ReadOnlyMemory<byte>> RunBatchAsync(
        IReadOnlyList<string> arguments,
        IReadOnlyList<string> objectIds,
        long maxOutputBytes,
        ReadDeadline deadline,
        CancellationToken ct)
    {
        EnsureStartable(arguments);

        BoundedGit.GitRunOptions options = new(maxOutputBytes, deadline.NextRun(arguments))
        {
            // The ids of the batch go to git on its stdin, one per
            // line: data of the call, never an argument of it. The
            // runner writes them while the answers come back, and
            // closes the pipe when they are written, so git sees the
            // end of its input and answers the rest.
            StandardInputWriter = async (stdin, token) =>
                await WriteObjectIdsAsync(stdin, objectIds, token).ConfigureAwait(false),
        };

        BoundedGit.GitRun run;
        try
        {
            // The deadline is what is left of the deadline of the whole
            // read, and at most the runner's own half a minute: the
            // batch reads the blobs of the links of a repository, and a
            // git that answers no longer than that is a git that does
            // not answer. The stderr of the run is capped by the
            // runner too, and a batch that hangs - a FIFO at the
            // alternates of the object store - is killed with its tree
            // and refused.
            run = await BoundedGit.RunAsync(_workingDirectory, arguments, options, ct).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            // The runner's own refusal - a git that could not start, a
            // deadline or a cap breached, a write of the ids that
            // failed, a read that failed - is the failure of this call,
            // with the kind the runner raised it with.
            throw new GitCliException(arguments, ex.Kind, Reason(ex.Message, arguments), ex);
        }

        if (run.ExitCode is not 0)
        {
            throw new GitCliException(arguments, run.ExitCode, run.SanitisedError);
        }

        return run.OutputMemory;
    }

    // The type and the size of every object, from the answers of the
    // size check: one answer per id, in the order the ids were written.
    // The ids are checked in chunks of at most 32,768, in order, and the
    // sizes of the answers are concatenated in that order. Each check
    // run has an output cap of ids x AnswerOverheadBytes, at most four
    // mebibytes, and the runner enforces it.
    // The size of an object that is no blob, or a blob above the bound
    // of the call, is no size at all: the answer of that id is null and
    // the bytes of the object are never asked for.
    private async Task<long[]> ReadObjectSizesAsync(
        IReadOnlyList<string> objectIds,
        int maxBytes,
        ReadDeadline deadline,
        CancellationToken ct)
    {
        long[] sizes = new long[objectIds.Count];
        int at = 0;
        while (at < objectIds.Count)
        {
            int count = Math.Min(32_768, objectIds.Count - at);
            List<string> ids = [];
            for (int i = 0; i < count; i++)
            {
                ids.Add(objectIds[at + i]);
            }

            long outputBytes = count * AnswerOverheadBytes;
            ReadOnlyMemory<byte> answers = await RunBatchAsync(_checkArguments, ids, outputBytes, deadline, ct).ConfigureAwait(false);
            long[] chunkSizes = ReadObjectSizes(answers, ids, maxBytes, _checkArguments, ct);
            Array.Copy(chunkSizes, 0, sizes, at, count);
            at += count;
        }

        return sizes;
    }

    // The answers of the size check, read out of the bytes git wrote:
    // one per id, in the order the ids were written - git answers in
    // the order it was asked. Every answer names the id it answers, the
    // type of the object and its size; an answer in no known form, or
    // an answer more or less than the ids asked for, is the failure of
    // a git that answered in no known form.
    internal static long[] ReadObjectSizes(
        ReadOnlyMemory<byte> stdout,
        IReadOnlyList<string> objectIds,
        int maxBytes,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        long[] sizes = new long[objectIds.Count];
        ReadOnlySpan<byte> answers = stdout.Span;
        int at = 0;
        for (int i = 0; i < objectIds.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            string header = ReadHeaderLine(answers, ref at)
                ?? throw new GitCliException(arguments, "the size check of git ended before the answer to " + ShownId(objectIds[i]) + ".");

            string[] fields = header.Split(' ');
            if (fields.Length is 2 && fields[0] == objectIds[i] && fields[1] is "missing")
            {
                // No object for an id the index names: the repository is
                // broken, the same failure as any other git call that
                // cannot read what the index names.
                throw new GitCliException(
                    arguments,
                    "the repository holds no object for " + ShownId(objectIds[i]) + ", an object the index names.");
            }

            if (fields.Length is not 3
                || fields[0] != objectIds[i]
                || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out long size))
            {
                throw new GitCliException(arguments, "the size check of git held an answer in no known form: " + Shown(header) + ".");
            }

            // No blob, or a blob above the bound: the answer of the id
            // is null and the bytes of the object are never asked for.
            sizes[i] = fields[1] is "blob" && size <= maxBytes ? size : -1;
        }

        // An answer more than the ids asked for: the output of the check
        // holds a line that no id asked for.
        if (at < answers.Length)
        {
            throw new GitCliException(arguments, "the size check of git held an answer no id asked for.");
        }

        return sizes;
    }

    // The bytes of the blobs that are kept, asked for in groups: the
    // ids of the call that are kept, in the order of the call, in
    // groups whose sizes and answer overheads stay at or under the bound
    // of a group. A single id is always a group of its own. One group
    // is one run of `cat-file --batch`, with the sum of its answers as
    // its output cap, and the answers of a group are read - and decoded
    // - before the next group is asked for, so the call never holds the
    // bytes of two groups and what the decode throws ends the call
    // before more is read. Every group runs under what is left of the
    // deadline of the whole read.
    private async Task ReadKeptBlobsAsync(
        IReadOnlyList<string> objectIds,
        long[] sizes,
        Func<byte[], string> decode,
        string?[] blobs,
        ReadDeadline deadline,
        CancellationToken ct)
    {
        List<int> kept = [];
        for (int i = 0; i < sizes.Length; i++)
        {
            if (sizes[i] >= 0)
            {
                kept.Add(i);
            }
        }

        int at = 0;
        while (at < kept.Count)
        {
            int end = GroupEnd(sizes, kept, at, out long outputBytes);
            List<string> ids = [];
            List<long> expected = [];
            for (int i = at; i < end; i++)
            {
                ids.Add(objectIds[kept[i]]);
                expected.Add(sizes[kept[i]]);
            }

            // The answers of the group, parsed out of the bytes the
            // runner collected and decoded by `decode` the moment a
            // blob is read: what the decode throws ends the call here,
            // before the next group is asked for. The run has its own
            // output cap, so an answer larger than the sizes of the
            // check allow breaches it and fails as the runner's typed
            // cap breach, and an answer whose size is not the size the
            // check named is refused (#1246 item 6).
            ReadOnlyMemory<byte> answers = await RunBatchAsync(_batchArguments, ids, outputBytes, deadline, ct).ConfigureAwait(false);
            List<string> texts = ReadBatchAnswers(answers, ids, expected, decode, _batchArguments, ct);
            for (int i = 0; i < texts.Count; i++)
            {
                blobs[kept[at + i]] = texts[i];
            }

            at = end;
        }
    }

    // The end of the group that starts at the kept id at `at`: the ids
    // that follow it while the size and answer overhead of every id in
    // the group stay at or under the bound of a group. A single id is
    // always a group of its own, however large. The sum for the group
    // is returned as its output cap.
    private static int GroupEnd(long[] sizes, List<int> kept, int at, out long outputBytes)
    {
        int end = at + 1;
        outputBytes = sizes[kept[at]] + AnswerOverheadBytes;
        while (end < kept.Count)
        {
            long next = sizes[kept[end]] + AnswerOverheadBytes;
            if (outputBytes + next > GroupBytes)
            {
                break;
            }

            outputBytes += next;
            end++;
        }

        return end;
    }

    // The ids of the batch on stdin, one per line: the runner writes
    // them while the answers come back, and closes the pipe when they
    // are written, so git sees the end of its input and answers the
    // rest. A write that fails is the failure of the run: the runner
    // answers it with the kind it carries - a pipe that broke, a
    // cancelled call - and never with a hang.
    private static async Task WriteObjectIdsAsync(Stream stdin, IReadOnlyList<string> objectIds, CancellationToken ct)
    {
        foreach (string objectId in objectIds)
        {
            await stdin.WriteAsync(Encoding.ASCII.GetBytes(objectId + "\n"), ct).ConfigureAwait(false);
        }

        await stdin.FlushAsync(ct).ConfigureAwait(false);
    }

    // The answers of the batch, read out of the bytes git wrote: one
    // per id, in the order the ids were written - git answers in the
    // order it was asked. Every answer names the id it answers, so an
    // answer that names another id, or one in no known form, is an
    // answer that cannot be followed. Every blob is decoded while it is
    // read, so the bytes of it live in the read alone and a bound on
    // the texts caps what the batch holds, not what it held (#781).
    //
    // The ids are the kept ones, and `sizes` holds the size the check
    // named for each (#1246 item 6): an answer that is no blob, or a
    // blob of another size - an object that changed between the two
    // calls, or a git that lies - is refused, never read as data. And
    // the output ends with the last answer: a byte after it is an
    // output no id asked for, refused the same way.
    internal static List<string> ReadBatchAnswers(
        ReadOnlyMemory<byte> stdout,
        IReadOnlyList<string> objectIds,
        IReadOnlyList<long> sizes,
        Func<byte[], string> decode,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        ReadOnlySpan<byte> answers = stdout.Span;
        List<string> blobs = [with(objectIds.Count)];
        int at = 0;
        for (int i = 0; i < objectIds.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            long size = ReadBatchHeader(answers, ref at, objectIds[i], sizes[i], arguments);
            byte[] blob = ReadBatchBlob(answers, ref at, size, arguments);

            // The blob is decoded the moment it is kept: its bytes are
            // dropped right after, and what the decode throws — the
            // byte bound of a caller among them — ends the call
            // before the next answer is read.
            blobs.Add(decode(blob));
        }

        if (at < answers.Length)
        {
            throw new GitCliException(arguments, "the batch output of git held bytes after the last answer, which no id asked for.");
        }

        return blobs;
    }

    // The header of one answer of the batch: the size of the blob it
    // announces, when it answers the id with a blob of the size the
    // check named. Every other header is refused: one the output ends
    // before, a missing object, one in no known form, and an object
    // that is not the one the check saw.
    private static long ReadBatchHeader(
        ReadOnlySpan<byte> answers,
        ref int at,
        string objectId,
        long expected,
        IReadOnlyList<string> arguments)
    {
        string header = ReadHeaderLine(answers, ref at)
            ?? throw new GitCliException(arguments, "the batch output of git ended before the answer to " + ShownId(objectId) + ".");

        string[] fields = header.Split(' ');
        ThrowIfMissing(fields, objectId, arguments);
        if (fields.Length is not 3
            || fields[0] != objectId
            || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out long size))
        {
            throw new GitCliException(arguments, "the batch output of git held an answer in no known form: " + Shown(header) + ".");
        }

        if (fields[1] is not "blob" || size != expected)
        {
            throw new GitCliException(
                arguments,
                "the batch answer to " + ShownId(objectId) + " is not the blob of "
                    + expected.ToString(CultureInfo.InvariantCulture) + " bytes its size check named: " + Shown(header) + ".");
        }

        return size;
    }

    // An answer that says the repository holds no object for the id:
    // the index names an object the repository lost, so the repository
    // is broken - the same failure as any other git call that cannot
    // read what the index names.
    private static void ThrowIfMissing(string[] fields, string objectId, IReadOnlyList<string> arguments)
    {
        if (fields.Length is not 2 || fields[0] != objectId || fields[1] is not "missing")
        {
            return;
        }

        throw new GitCliException(
            arguments,
            "the repository holds no object for " + ShownId(objectId) + ", an object the index names.");
    }

    // The bytes of one blob and the newline after them, so the output
    // stays in step for the answer that follows: an output that ends
    // before them, or holds no newline after them, cannot be followed.
    private static byte[] ReadBatchBlob(
        ReadOnlySpan<byte> stdout,
        ref int at,
        long size,
        IReadOnlyList<string> arguments)
    {
        long left = stdout.Length - at;
        if (size > left - 1 || stdout[at + (int)size] is not (byte)'\n')
        {
            throw new GitCliException(arguments, "the batch output of git held the bytes of a blob in no known form.");
        }

        byte[] blob = stdout.Slice(at, (int)size).ToArray();
        at += (int)size + 1;
        return blob;
    }

    // A header of an answer as a failure message shows it: git's stdout
    // is the repository's text, so it is cut at ShownHeaderBytes and
    // escaped by the one sanitiser of a git's text (BoundedGit.
    // SanitiseUntrusted - a control character, a backtick and a
    // backslash in their escaped form), so a header cannot flood a
    // message or forge a line of it (#1246 item 4). The header was read
    // as Latin-1, one character per byte, so its bytes come back whole.
    private static string Shown(string header)
    {
        bool cut = header.Length > ShownHeaderBytes;
        byte[] bytes = Encoding.Latin1.GetBytes(cut ? header[..ShownHeaderBytes] : header);
        string shown = BoundedGit.SanitiseUntrusted(bytes, out _);
        return cut
            ? shown + string.Create(CultureInfo.InvariantCulture, $" [header cut at {ShownHeaderBytes} bytes]")
            : shown;
    }

    // An object id as a failure message shows it, in quotes (#1246): the
    // ids are hex from git's own listing, but they are the repository's
    // text all the same, so they are cut at ShownIdCharacters and escaped
    // by the one sanitiser of a git's text, the way a header is. A quote
    // inside the id is escaped too (\u0027, the sanitiser's own form; its
    // backslash is doubled already), so an id cannot close the quotes the
    // message puts around it.
    private static string ShownId(string objectId)
    {
        bool cut = objectId.Length > ShownIdCharacters;
        string sanitised = BoundedGit.SanitiseUntrusted(Encoding.UTF8.GetBytes(cut ? objectId[..ShownIdCharacters] : objectId), out _);
        string shown = sanitised.Replace("'", "\\u0027", StringComparison.Ordinal);
        return "'" + shown + (cut ? "' [id cut]" : "'");
    }

    // One line of the batch output, without its newline: the header of
    // an answer. Null when the output ends before the first byte of
    // the line; a line the output ends inside is returned as the part
    // of it that came, and the answer built on it is in no known form.
    private static string? ReadHeaderLine(ReadOnlySpan<byte> stdout, ref int at)
    {
        if (at >= stdout.Length)
        {
            return null;
        }

        int newline = stdout[at..].IndexOf((byte)'\n');
        if (newline < 0)
        {
            string partial = Encoding.Latin1.GetString(stdout[at..]);
            at = stdout.Length;
            return partial;
        }

        string line = Encoding.Latin1.GetString(stdout.Slice(at, newline));
        at += newline + 1;
        return line;
    }

    // The one deadline of a whole read of blobs (#1246 item 5): started
    // when the read starts, on the client's clock, and shared by the
    // size check and every group. Each run gets what is left of it, at
    // most the runner's own half a minute; a read with nothing left is
    // the typed timeout (GitReadBreachKind.Timeout) before the next run
    // starts - the runner's own refusal of a run that ran out says the
    // same.
    private sealed class ReadDeadline(TimeProvider time, TimeSpan budget)
    {
        private readonly long _started = time.GetTimestamp();

        // The deadline of the next run: what is left of the budget, at
        // most the runner's own; none left is the timeout of the read.
        internal TimeSpan NextRun(IReadOnlyList<string> arguments)
        {
            TimeSpan left = budget - time.GetElapsedTime(_started);
            if (left <= TimeSpan.Zero)
            {
                throw new GitCliException(
                    arguments,
                    GitReadBreachKind.Timeout,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"timed out: the read of the blobs ran past its deadline of {budget.TotalSeconds:0.##}s"));
            }

            return left < _runDeadline ? left : _runDeadline;
        }
    }
}
