using System.Globalization;
using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The one batched blob reader of a head walk (#934) against a real <c>git cat-file --batch</c>: a clean read through the batch, the
/// per-blob cap refused before anything is written, the run's total byte cap refused before the request, a missing object and a
/// listing that lied breaking the batch (every later read refused with the same reason, no new git), and a disposed batch -
/// each refusal through the text read and the raw byte read alike (case 0013: ReadBlobBytesAsync, the core both sit on). The
/// tests change the current directory and environment variables of the test process, and put them back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitObjectBatchRealGitTests : IDisposable
{
    private const string Absent = "0123456789abcdef0123456789abcdef01234567";

    private const long OneMiB = 1024 * 1024;

    private readonly ProcessStateScope _state = new("GIT_DIR", "GIT_WORK_TREE");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-gitbatch-").FullName);

    public GitObjectBatchRealGitTests()
    {
        // Outside every fixture: the resolver skips PATH entries below the current directory.
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        Directory.SetCurrentDirectory(outside);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private async Task<string> RepositoryWithAsync(params (string Path, string Text)[] files)
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        foreach ((string path, string text) in files)
        {
            RealGit.Write(repository, path, text);
        }

        _ = await RealGit.CommitAllAsync(repository, Token);
        return repository;
    }

    private static async Task<GitTreeEntry> EntryOfAsync(string repository, string path)
    {
        string commit = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);
        IReadOnlyList<GitTreeEntry> entries = await GitObjects.ListTreeAsync(repository, commit, 1_000_000, Token);
        return entries.Single(e => string.Equals(e.Path, path, StringComparison.Ordinal));
    }

    // One read of the batch, through the text read or the byte read (case 0013 R-003: the opsec gate reads raw bytes). Both
    // public reads sit on one core, so every refusal of the entry, the caps, the deadline and the cancel is the same either way.
    private static async Task ReadAsync(GitObjectBatch batch, bool bytes, GitTreeEntry entry, CancellationToken ct)
    {
        if (bytes)
        {
            _ = await batch.ReadBlobBytesAsync(entry, ct);
            return;
        }

        _ = await batch.ReadBlobTextAsync(entry, ct);
    }

    // The words of one read that must be refused, through the read the row names.
    private static async Task<string> RefusalAsync(GitObjectBatch batch, bool bytes, GitTreeEntry entry)
    {
        GitReadException refused = await Assert.ThrowsAsync<GitReadException>(async () => await ReadAsync(batch, bytes, entry, Token));
        return refused.Message;
    }

    // ---- a clean read

    [Fact]
    public async Task ABatch_ReadsSeveralBlobsInOrderThroughOneGitAsync()
    {
        string repository = await RepositoryWithAsync(("a.txt", "line one\r\nline two\n"), ("b.txt", "bee"), ("empty.txt", string.Empty));
        using GitObjectBatch batch = new(repository, OneMiB, 100 * OneMiB);

        Assert.Equal("line one\r\nline two\n", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "a.txt"), Token));
        Assert.Equal("bee", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "b.txt"), Token));
        Assert.Equal(string.Empty, await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "empty.txt"), Token));
        // The same blob again: the batch holds no state per blob, and the stream is still in step.
        Assert.Equal("bee", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "b.txt"), Token));
    }

    [Fact]
    public async Task ABatch_DropsOneLeadingByteOrderMarkLikeTheOneShotReadAsync()
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        RealGit.WriteBytes(repository, "one.txt", [0xEF, 0xBB, 0xBF, .. "x"u8]);
        RealGit.WriteBytes(repository, "two.txt", [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. "x"u8]);
        _ = await RealGit.CommitAllAsync(repository, Token);
        using GitObjectBatch batch = new(repository, OneMiB, 100 * OneMiB);

        Assert.Equal("x", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "one.txt"), Token));
        Assert.Equal(char.ConvertFromUtf32(0xFEFF) + "x", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "two.txt"), Token));
    }

    [Fact]
    public async Task TheByteRead_ServesABlobByteForByte_WithNoDecodeAndNoByteOrderMarkRuleAsync()
    {
        byte[] binary = [0x00, 0xFF, 0xFE, 0x0A, 0x0D, 0x00, .. "zzqblob"u8, 0xC3];
        byte[] bom = [0xEF, 0xBB, 0xBF, .. "x"u8];
        byte[] latin = [0xFF, 0xFE, 0x41, 0x00];
        string repository = await RepositoryWithAsync();
        RealGit.WriteBytes(repository, "blob.bin", binary);
        RealGit.WriteBytes(repository, "bom.txt", bom);
        RealGit.WriteBytes(repository, "bad.txt", latin);
        _ = await RealGit.CommitAllAsync(repository, Token);
        using GitObjectBatch batch = new(repository, OneMiB, 100 * OneMiB);
        GitTreeEntry bad = await EntryOfAsync(repository, "bad.txt");

        Assert.Equal(binary, await batch.ReadBlobBytesAsync(await EntryOfAsync(repository, "blob.bin"), Token));
        Assert.Equal(bom, await batch.ReadBlobBytesAsync(await EntryOfAsync(repository, "bom.txt"), Token));
        // The text read refuses the blob that is not UTF-8 as the entry's own failure; the byte read serves it after.
        _ = await Assert.ThrowsAsync<GitReadException>(async () => await batch.ReadBlobTextAsync(bad, Token));
        Assert.Equal(latin, await batch.ReadBlobBytesAsync(bad, Token));
    }

    [Fact]
    public async Task ByteAndTextReads_ShareOneBatch_AndStayInStepAsync()
    {
        string repository = await RepositoryWithAsync(("a.txt", "alpha\n"), ("b.bin", "\u0000\u0001"), ("empty.bin", string.Empty));
        using GitObjectBatch batch = new(repository, OneMiB, 100 * OneMiB);

        GitTreeEntry alpha = await EntryOfAsync(repository, "a.txt");

        // Text, bytes, bytes, then the first blob again as bytes: one stream, in step after every kind of answer.
        string text = await batch.ReadBlobTextAsync(alpha, Token);
        byte[][] raw =
        [
            await batch.ReadBlobBytesAsync(await EntryOfAsync(repository, "b.bin"), Token),
            await batch.ReadBlobBytesAsync(await EntryOfAsync(repository, "empty.bin"), Token),
            await batch.ReadBlobBytesAsync(alpha, Token),
        ];

        byte[][] expected = [[0x00, 0x01], [], "alpha\n"u8.ToArray()];

        Assert.Equal("alpha\n", text);
        Assert.Equal(expected, raw);
    }

    [Fact]
    public async Task ABatch_ReadsABlobExactlyAtThePerBlobCapAsync()
    {
        string repository = await RepositoryWithAsync(("exact.txt", new string('x', (int)OneMiB)));
        using GitObjectBatch batch = new(repository, OneMiB, 100 * OneMiB);

        string text = await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "exact.txt"), Token);

        Assert.Equal((int)OneMiB, text.Length);
    }

    // ---- the per-blob cap

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABlobOverThePerBlobCap_IsRefusedBeforeGitIsAskedAndTheBatchReadsOnAsync(bool bytes)
    {
        string repository = await RepositoryWithAsync(("big.txt", new string('x', (int)OneMiB + 1)), ("small.txt", "ok"));
        using GitObjectBatch batch = new(repository, OneMiB, 100 * OneMiB);

        string ex = await RefusalAsync(batch, bytes, await EntryOfAsync(repository, "big.txt"));

        Assert.Equal($"big.txt: {OneMiB + 1} bytes, over the limit of {OneMiB} bytes", ex);
        // Nothing reached git, so the stream is in step and the next honest read is served.
        Assert.Equal("ok", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "small.txt"), Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEntryTheOneShotReadRefuses_IsRefusedByTheBatchWithTheSameWordsAsync(bool bytes)
    {
        string repository = await RepositoryWithAsync(("a.txt", "hello\n"));
        using GitObjectBatch batch = new(repository, 100, 1000);

        string link = await RefusalAsync(batch, bytes, new GitTreeEntry("120000", GitTreeEntryType.Blob, Absent, 5, "x.txt"));
        string tree = await RefusalAsync(batch, bytes, new GitTreeEntry("040000", GitTreeEntryType.Tree, Absent, 5, "t"));
        string unknown = await RefusalAsync(batch, bytes, new GitTreeEntry("100644", GitTreeEntryType.Blob, Absent, Size: null, "u.txt"));

        Assert.Equal("x.txt: a symbolic link is not read as file content", link);
        Assert.Equal("t: not a blob", tree);
        Assert.Equal("u.txt: size unknown, over the limit of 100 bytes", unknown);
        Assert.Equal("hello\n", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "a.txt"), Token));
    }

    // ---- the run's total byte cap

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheTotalByteCap_ReachedMidRun_BreaksTheBatch_AndEveryLaterReadIsRefusedEvenASmallerOneAsync(bool bytes)
    {
        string repository = await RepositoryWithAsync(
            ("a.txt", "1234"), ("b.txt", "5678"), ("c.txt", "9012"), ("d.txt", "3456"), ("e.txt", "7"));
        using GitObjectBatch batch = new(repository, 100, 10);

        Assert.Equal("1234", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "a.txt"), Token));
        Assert.Equal("5678", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "b.txt"), Token));

        // 8 of 10 bytes served: another 4 would pass the cap, so the read is refused with the cap and the count, and the
        // breach BREAKS the batch: every later read answers no further reads, with the breach as the reason.
        string breach = await RefusalAsync(batch, bytes, await EntryOfAsync(repository, "c.txt"));
        string same = await RefusalAsync(batch, bytes, await EntryOfAsync(repository, "d.txt"));
        // One byte would still fit the 2 bytes left: the cap was passed, so it is not renegotiated down for a smaller blob.
        string smaller = await RefusalAsync(batch, bytes, await EntryOfAsync(repository, "e.txt"));

        const string reason = "c.txt: 4 bytes would pass the batch's cap of 10 bytes served (8 so far); the cap breaks the batch, fail closed";
        Assert.StartsWith($"git cat-file --batch: {reason}", breach, StringComparison.Ordinal);
        Assert.Equal($"git cat-file --batch answers no further reads: {reason}", same);
        Assert.Equal(same, smaller);
    }

    [Fact]
    public async Task TheTotalByteCap_MetExactly_ServesTheLastBlobWholeAsync()
    {
        string repository = await RepositoryWithAsync(("a.txt", "1234"), ("b.txt", "5678"));
        using GitObjectBatch batch = new(repository, 100, 8);

        Assert.Equal("1234", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "a.txt"), Token));
        Assert.Equal("5678", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "b.txt"), Token));
    }

    // ---- a broken batch

    // A missing object and a listing that lied about a size both break the batch: the refused read names the breach, and
    // every later read - of any blob, through either read - is refused with the same reason, no new git.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task ABrokenAnswer_BreaksTheBatch_AndEveryLaterReadIsRefusedWithTheSameReasonAsync(bool bytes, bool missingObject)
    {
        string repository = await RepositoryWithAsync(("a.txt", "hello\n"), ("b.txt", "bee"));
        GitTreeEntry good = await EntryOfAsync(repository, "a.txt");
        GitTreeEntry other = await EntryOfAsync(repository, "b.txt");
        using GitObjectBatch batch = new(repository, 100, 1000);
        Assert.Equal("hello\n", await batch.ReadBlobTextAsync(good, Token));
        GitTreeEntry broken = missingObject ? new GitTreeEntry("100644", GitTreeEntryType.Blob, Absent, 5, "gone.txt") : good with { Size = 3 };
        string reason = missingObject
            ? $"the repository holds no object for 'gone.txt' ({Absent}), which its own tree lists"
            : $"answered 6 bytes for '{good.Oid}', which its own tree lists as 3 bytes";

        string[] refusals = [await RefusalAsync(batch, bytes, broken), await RefusalAsync(batch, bytes, good), await RefusalAsync(batch, !bytes, other)];

        Assert.StartsWith($"git cat-file --batch: {reason}", refusals[0], StringComparison.Ordinal);
        string later = $"git cat-file --batch answers no further reads: {reason}";
        Assert.Equal([later, later], refusals[1..], StringComparer.Ordinal);
    }

    [Fact]
    public async Task ABlobThatIsNotUtf8_RefusesItsEntryAlone_AndTheNextReadIsServedAsync()
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        RealGit.WriteBytes(repository, "bad.txt", [0xFF, 0xFE, 0x41, 0x00]);
        RealGit.Write(repository, "ok.txt", "fine");
        _ = await RealGit.CommitAllAsync(repository, Token);
        using GitObjectBatch batch = new(repository, 100, 1000);

        GitReadException bad = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "bad.txt"), Token));

        Assert.Equal(
            "git cat-file --batch: bad.txt: output is not valid UTF-8 (UTF-16 or another encoding is not read)",
            bad.Message);
        // The discrimination (m1): the old behaviour broke the batch here, and this read would have been refused with
        // "answers no further reads". The stream was in step, so it is served - and so is a second read of the bad blob's
        // refusal, the batch still alive.
        Assert.Equal("fine", await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "ok.txt"), Token));
        GitReadException again = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "bad.txt"), Token));
        Assert.Equal(bad.Message, again.Message);
    }

    [Fact]
    public async Task RefusedNonUtf8Blobs_StillCountTowardTheCap_AndTheCapRefusalBreaksTheBatchAsync()
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        RealGit.WriteBytes(repository, "bad1.txt", [0xFF, 0xFE, 0x41, 0x00]);
        RealGit.WriteBytes(repository, "bad2.txt", [0xFF, 0xFE, 0x42, 0x00]);
        RealGit.WriteBytes(repository, "bad3.txt", [0xFF, 0xFE, 0x43, 0x00]);
        RealGit.Write(repository, "ok.txt", "1");
        _ = await RealGit.CommitAllAsync(repository, Token);
        // Ten bytes of budget; each refused blob is four bytes read off the pipe.
        using GitObjectBatch batch = new(repository, 100, 10);

        GitReadException first = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "bad1.txt"), Token));
        GitReadException second = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "bad2.txt"), Token));
        // 8 of 10 counted by the two refused blobs alone: a third four-byte blob passes the cap.
        GitReadException capped = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "bad3.txt"), Token));
        // One byte would fit the two bytes left, but the cap broke the batch.
        GitReadException later = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(await EntryOfAsync(repository, "ok.txt"), Token));

        Assert.Contains("output is not valid UTF-8", first.Message, StringComparison.Ordinal);
        Assert.Contains("output is not valid UTF-8", second.Message, StringComparison.Ordinal);
        const string reason = "bad3.txt: 4 bytes would pass the batch's cap of 10 bytes served (8 so far); the cap breaks the batch, fail closed";
        Assert.StartsWith($"git cat-file --batch: {reason}", capped.Message, StringComparison.Ordinal);
        Assert.Equal($"git cat-file --batch answers no further reads: {reason}", later.Message);
    }

    // ---- a fake git on the PATH: the stream shapes a real git does not write (m4)
    //
    // The batch resolves git by PATH (outside the repository), so a fake `git` script that reads the one request line and
    // then writes what the test needs is the seam that reaches the stream-shape and deadline failures; the script is
    // planted outside the repository and the PATH put back by the state scope. POSIX shell: skipped on Windows.

    private const string FakeOid = Absent;

    private static GitTreeEntry FakeEntry => new("100644", GitTreeEntryType.Blob, FakeOid, 5, "a.txt");

    private GitObjectBatch BatchOverFakeGit(string script)
        => BatchOverFakeGit(script, maxBlobBytes: 100, maxTotalBytes: 1000, deadline: null);

    private GitObjectBatch BatchOverFakeGit(string script, long maxBlobBytes, long maxTotalBytes, TimeSpan? deadline)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fake git is a POSIX shell script");
        string repository = PlantedGit.CreateRepository(_base, "fake-repo-" + Guid.NewGuid().ToString("N"));
        string bin = Path.Combine(_base, "fake-bin-" + Guid.NewGuid().ToString("N"));
        _ = PlantedGit.Plant(bin, "#!/bin/sh\nread request\n" + script);
        ProcessStateScope.SetPath(bin, "/usr/bin", "/bin");

        // The fake git sits in a user-owned directory, which the ownership check of git (#1042) refuses: the seam
        // answers it as root-owned, so these rows keep pinning the batch protocol and nothing else.
        RootOwnedSeam.Set();
        return deadline is { } given
            ? new GitObjectBatch(repository, maxBlobBytes, maxTotalBytes, given)
            : new GitObjectBatch(repository, maxBlobBytes, maxTotalBytes);
    }

    // M1': the deadline fires during the decode refusal of a non-UTF-8 blob. The fake git answers with a big payload whose
    // LAST byte is not UTF-8 (the strict decode scans the whole payload before it refuses), then stays alive. The window
    // between the trailer's read and the end of the decode cannot be pinned to one instant, so the deadline is scanned over
    // short values: wherever it falls - while the payload streams (the deadline's own Fail), inside the decode (the late
    // break), or after the refusal (the git stays alive, so the next read waits for the deadline) - the NEXT read must be
    // refused with the DEADLINE word, never the stream's. Without the break of the decode arm, an iteration whose deadline
    // lands in the decode finds the tree killed and a stream that ended, and the refusal blames the stream.
    [Fact]
    public async Task TheDeadlineDuringTheDecodeRefusal_RefusesTheNextReadWithTheDeadlineWord_NeverTheStreamsAsync()
    {
        // Lines of 127 two-byte characters and a line feed (255 bytes), so the strict decode runs the slow multi-byte path
        // (an all-ASCII payload decodes vectorised in tens of ms - too narrow a window to land a deadline in).
        const int PayloadBytes = 255 * 400_000;
        GitTreeEntry entry = new("100644", GitTreeEntryType.Blob, FakeOid, PayloadBytes + 1, "a.txt");
        string script = $"printf '{FakeOid} blob {PayloadBytes + 1}\\n'\n"
            + $"yes \"$(printf '\\303\\251%.0s' $(seq 127))\" | head -c {PayloadBytes}\n"
            + "printf '\\377\\n'\n"
            + "exec sleep 120\n";

        // Calibration: one read under the production 30 s deadline, timed to its decode refusal (E). The deadline that
        // lands inside the strict decode is just under E; the decode itself (D) is timed on the same payload shape. The
        // scan runs over [E - 2D, E + D] in 1 ms steps (box-independent, strided below) and stops at the third witness (an iteration
        // whose first read is the decode's refusal and whose next read is the broken batch's). With no witness the
        // calibration is redone ONCE and the window rescanned before the row fails: a box that drifted between the
        // calibration and the scan is the one cause worth a second look; a second miss is a failure, never a skip.
        // The first calibration run is cold (page-ins, JIT), so E is the fastest of three: the warm figure the scan meets.
        // A slow box widens the window (D grows) and every iteration spawns a git, so each attempt is capped: at most
        // MaxIterations deadlines (a window wider than that is walked in equal strides, so its whole span is still met)
        // and MaxScanTime of wall clock. The failure names the window, the stride, the last deadline reached and the cap
        // that stopped the scan.
        const int Witnesses = 3;
        const int MaxIterations = 400;
        TimeSpan maxScanTime = TimeSpan.FromSeconds(90);
        StringBuilder outcomes = new();
        int insideTheDecode = 0;
        string window = string.Empty;
        for (int attempt = 0; attempt < 2 && insideTheDecode is 0; attempt++)
        {
            (int lower, int upper, TimeSpan decodeTime) = await CalibrateAsync(script, entry, PayloadBytes);
            int stride = Math.Max(1, (int)Math.Ceiling((upper - lower + 1) / (double)MaxIterations));
            System.Diagnostics.Stopwatch scanClock = System.Diagnostics.Stopwatch.StartNew();
            int iterations = 0;
            int reached = lower;
            string stoppedBy = "the window's end";
            for (int milliseconds = lower; milliseconds <= upper; milliseconds += stride)
            {
                string? cap = ScanCap(insideTheDecode >= Witnesses, iterations, MaxIterations, scanClock.Elapsed, maxScanTime);
                if (cap is not null)
                {
                    stoppedBy = cap;
                    break;
                }

                iterations++;
                reached = milliseconds;
                char outcome = await ReadTwiceAndClassifyAsync(script, entry, milliseconds);
                outcomes.Append(outcome);
                insideTheDecode += outcome is 'B' ? 1 : 0;
            }

            window += string.Create(
                CultureInfo.InvariantCulture,
                $"[attempt {attempt + 1}: window {lower}..{upper} ms (E {upper - (int)Math.Ceiling(decodeTime.TotalMilliseconds)} ms, decode {decodeTime.TotalMilliseconds:0} ms), stride {stride} ms, scanned {lower}..{reached} ms in {iterations} iterations and {scanClock.Elapsed.TotalSeconds:0.0} s, stopped by {stoppedBy}] ");
            outcomes.Append('|');
        }

        Assert.True(
            insideTheDecode >= 1,
            $"no deadline landed inside the decode: {window}{outcomes}");
    }

    // What stops one scan attempt before the window's end, or null to go on: the third witness, the iteration cap or the
    // wall-clock cap, named for the failure message.
    private static string? ScanCap(bool enoughWitnesses, int iterations, int maxIterations, TimeSpan elapsed, TimeSpan maxScanTime)
    {
        if (enoughWitnesses)
        {
            return "the third witness";
        }

        if (iterations >= maxIterations)
        {
            return string.Create(CultureInfo.InvariantCulture, $"the iteration cap ({maxIterations})");
        }

        return elapsed >= maxScanTime
            ? string.Create(CultureInfo.InvariantCulture, $"the wall-clock cap ({maxScanTime.TotalSeconds:0} s)")
            : null;
    }

    // One iteration of the scan: two reads under a deadline of the given milliseconds. The next read must carry the
    // deadline's word and never the stream's; the outcome is 'B' when the first read was the decode's refusal and the batch
    // broke behind it (a witness), 'u' / 'b' for one of the two alone and 'f' for neither.
    private async Task<char> ReadTwiceAndClassifyAsync(string script, GitTreeEntry entry, int milliseconds)
    {
        (string first, string later) = await ReadTwiceUnderAsync(script, entry, TimeSpan.FromMilliseconds(milliseconds));

        // The refusal after the break is the batch's word; a read that itself waited out the deadline is the Fail's.
        // Either way the deadline's sentence is there and the stream's is not. DeadlineReason floors to whole
        // seconds, so a sub-second deadline reads "0s": only the stable part is pinned.
        string note = string.Create(CultureInfo.InvariantCulture, $"deadline {milliseconds} ms; the first read said: {first}; the next said: {later}");
        Assert.True(later.Contains("the answer for 'a.txt' timed out after", StringComparison.Ordinal), note);
        Assert.False(later.Contains("ended", StringComparison.Ordinal), note);

        // Phase (b): the first read was refused by the decode and the batch broke behind it with the deadline's word.
        bool utf8 = first.Contains("not valid UTF-8", StringComparison.Ordinal);
        bool broken = later.Contains("answers no further reads: ", StringComparison.Ordinal);
        return (utf8, broken) switch
        {
            (true, true) => 'B',
            (true, false) => 'u',
            (false, true) => 'b',
            _ => 'f',
        };
    }

    // One calibration: E (the fastest of three reads to the decode refusal, under the production deadline) and D (the
    // strict decode alone), as the scan window [E - 2D, E + D] in whole milliseconds.
    private async Task<(int Lower, int Upper, TimeSpan DecodeTime)> CalibrateAsync(string script, GitTreeEntry entry, int payloadBytes)
    {
        TimeSpan refusalAt = TimeSpan.MaxValue;
        for (int run = 0; run < 3; run++)
        {
            using GitObjectBatch calibration = BatchOverFakeGit(script, payloadBytes + 1, payloadBytes * 6L, deadline: null);
            System.Diagnostics.Stopwatch refusalClock = System.Diagnostics.Stopwatch.StartNew();
            GitReadException refused = await Assert.ThrowsAsync<GitReadException>(
                async () => await calibration.ReadBlobTextAsync(entry, Token));
            refusalAt = refusalAt < refusalClock.Elapsed ? refusalAt : refusalClock.Elapsed;
            Assert.Contains("not valid UTF-8", refused.Message, StringComparison.Ordinal);
        }

        TimeSpan decodeTime = TimeTheStrictDecode(payloadBytes);
        int decodeMs = (int)Math.Ceiling(decodeTime.TotalMilliseconds);
        int refusalMs = (int)Math.Ceiling(refusalAt.TotalMilliseconds);
        return (Math.Max(1, refusalMs - (2 * decodeMs)), refusalMs + decodeMs, decodeTime);
    }

    private async Task<(string First, string Later)> ReadTwiceUnderAsync(string script, GitTreeEntry entry, TimeSpan? deadline)
    {
        using GitObjectBatch batch = BatchOverFakeGit(script, entry.Size!.Value, entry.Size.Value * 6L, deadline);
        GitReadException first = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(entry, Token));
        GitReadException later = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(entry, Token));
        return (first.Message, later.Message);
    }

    // The strict decode of a payload whose last byte is not UTF-8, timed: the width of the window the deadline can land in.
    private static TimeSpan TimeTheStrictDecode(int payloadBytes)
    {
        byte[] sample = new byte[payloadBytes + 1];
        // The fake git's shape: lines of 127 two-byte characters and a line feed (255 bytes).
        for (int at = 0; at < payloadBytes; at++)
        {
            int column = at % 255;
            sample[at] = column switch
            {
                254 => (byte)'\n',
                _ when column % 2 is 0 => 0xC3,
                _ => 0xA9,
            };
        }

        sample[payloadBytes] = 0xFF;
        UTF8Encoding strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            _ = strict.GetString(sample);
        }
        catch (DecoderFallbackException)
        {
            // The expected refusal: only its duration is wanted.
        }

        return clock.Elapsed;
    }

    [Fact]
    public void TheDeadlineSeam_RefusesAZeroANegativeAndAnInfiniteDeadline()
    {
        foreach (TimeSpan refused in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-5), Timeout.InfiniteTimeSpan })
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => new GitObjectBatch(_base, 100, 1000, refused));
        }
    }

    [Fact]
    public async Task AStalledAnswer_RefusesThroughTheDeadlineWording_AndBreaksTheBatchAsync()
    {
        // This row runs under the production default of 30s (the injectable seam is the other rows'): a real 30s stall
        // (git reads the request and says nothing), so this one test costs ~30s.
        // `exec sleep` keeps the stall one process, killed with the tree at the deadline.
        using GitObjectBatch batch = BatchOverFakeGit("exec sleep 120\n");
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        GitReadException stalled = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(FakeEntry, Token));
        clock.Stop();
        GitReadException later = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(FakeEntry, Token));

        Assert.Equal("git cat-file --batch: the answer for 'a.txt' timed out after 30s", stalled.Message);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(29), TimeSpan.FromSeconds(100));
        Assert.Equal("git cat-file --batch answers no further reads: the answer for 'a.txt' timed out after 30s", later.Message);
        // The one wording (row 3): the failing read and the refusal behind it carry the SAME deadline text, built by the
        // one DeadlineReason. The late break (a deadline landing right after a serve) uses that same builder, but its
        // window cannot be driven (see the cancel tests below), so the shared text is pinned through the catch's path.
        const string reason = "the answer for 'a.txt' timed out after 30s";
        Assert.StartsWith($"git cat-file --batch: {reason}", stalled.Message, StringComparison.Ordinal);
        Assert.EndsWith(reason, later.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("cancelled", later.Message, StringComparison.Ordinal);
    }

    // The window the serve once left open (a deadline or cancel landing between a serve's return and the registration's
    // disposal) is closed: the decision is taken after the registration is disposed, so what it sees is final. The file
    // pins the outcomes of that decision that a fake git and a token can reach: the caller's cancel mid-walk is the
    // walk's cancellation (an OCE, never a Fail) and the batch breaks with the cancel word, also when the cancel comes
    // on the read after a serve; the deadline's word stays the deadline's (the stall test above). DecideAfterServe is a
    // private instance method, so the decision itself is not called from here; the deadline is reached through the
    // internal constructor seam.
    //
    // The two "wins before the token" cases, noted for both words: a caller's cancel that lands before the read observes
    // it is still the cancellation (the token is checked first); and a DEADLINE that fires before the caller's token is
    // seen breaks the batch with the deadline's word, never the stream's - the stall test pins that path (the kill's end
    // of the stream comes back as the deadline's Fail). The deadline firing during a refused decode is pinned by the
    // decode row above (a calibrated scan over the injectable deadline, asserting at least one iteration lands inside
    // the decode).

    // The deadline of one request under the injectable seam, for both reads: the refused read and the one behind it name
    // the deadline, never the stream.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStalledAnswer_UnderAShortDeadline_RefusesEitherReadWithTheDeadlineWordAsync(bool bytes)
    {
        using GitObjectBatch batch = BatchOverFakeGit("exec sleep 120\n", maxBlobBytes: 100, maxTotalBytes: 1000, deadline: TimeSpan.FromSeconds(1));

        string[] refusals = [await RefusalAsync(batch, bytes, FakeEntry), await RefusalAsync(batch, !bytes, FakeEntry)];

        const string reason = "the answer for 'a.txt' timed out after 1s";
        Assert.Equal(["git cat-file --batch: " + reason, "git cat-file --batch answers no further reads: " + reason], refusals, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACallersCancelWhileAReadWaits_ThrowsTheCancellation_AndTheNextReadIsRefusedWithTheCancelWordAsync(bool bytes)
    {
        using GitObjectBatch batch = BatchOverFakeGit("exec sleep 120\n");
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        // The read starts FIRST and waits on the silent git; the cancel comes after, never armed before the call.
        OperationCanceledException cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            Task read = ReadAsync(batch, bytes, FakeEntry, cancel.Token);
            cancel.CancelAfter(TimeSpan.FromMilliseconds(300));
            await read;
        });
        clock.Stop();
        string later = await RefusalAsync(batch, bytes, FakeEntry);

        // The cancel, not the 30s deadline, ended the wait; it is not a GitReadException; the break word is the cancel's.
        Assert.IsNotType<GitReadException>(cancelled);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"the wait ended after {clock.Elapsed}, so the deadline answered, not the cancel");
        Assert.Equal("git cat-file --batch answers no further reads: the run was cancelled", later);
        Assert.DoesNotContain("timed out", later, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACallersCancelWhileTheReadAfterAServeWaits_ThrowsTheCancellation_AndRefusesTheNextReadWithTheCancelWordAsync()
    {
        // The walk's shape around the race: one answer served whole, the next read cancelled while it waits.
        using GitObjectBatch batch = BatchOverFakeGit($"printf '{FakeOid} blob 5\\nhello\\n'\nexec sleep 120\n");
        Assert.Equal("hello", await batch.ReadBlobTextAsync(FakeEntry, Token));
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        // The read starts FIRST and waits on the silent git; the cancel comes after, never armed before the call.
        OperationCanceledException cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            Task<string> read = batch.ReadBlobTextAsync(FakeEntry, cancel.Token);
            cancel.CancelAfter(TimeSpan.FromMilliseconds(300));
            _ = await read;
        });
        GitReadException later = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(FakeEntry, Token));

        Assert.IsNotType<GitReadException>(cancelled);
        Assert.Equal("git cat-file --batch answers no further reads: the run was cancelled", later.Message);
    }

    [Fact]
    public async Task ATokenCancelledBeforeTheRead_ThrowsTheCancellation_AndDoesNotBreakTheBatchAsync()
    {
        using GitObjectBatch batch = BatchOverFakeGit($"printf '{FakeOid} blob 5\\nhello\\n'\nexec sleep 120\n");
        using CancellationTokenSource cancel = new();
        await cancel.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await batch.ReadBlobTextAsync(FakeEntry, cancel.Token));

        // Nothing was written, so the batch is not broken: the next read is served.
        Assert.Equal("hello", await batch.ReadBlobTextAsync(FakeEntry, Token));
    }

    [Fact]
    public async Task AChildThatDiesAfterTheHeader_EndsThePayloadEarly_AndBreaksTheBatchAsync()
    {
        using GitObjectBatch batch = BatchOverFakeGit($"printf '{FakeOid} blob 5\\nab'\nexit 0\n");

        GitReadException died = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(FakeEntry, Token));
        GitReadException later = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(FakeEntry, Token));

        string reason = $"the batch output ended before the 5 bytes of '{FakeOid}' were whole";
        Assert.StartsWith($"git cat-file --batch: {reason}", died.Message, StringComparison.Ordinal);
        Assert.Equal($"git cat-file --batch answers no further reads: {reason}", later.Message);
    }

    [Fact]
    public async Task AHeaderOverTheFourKiBCap_BreaksTheBatchAsync()
    {
        // 5000 characters and no line feed: the cap is passed before the stream ends.
        using GitObjectBatch batch = BatchOverFakeGit("printf '%05000d' 0\nsleep 2\n");

        GitReadException over = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(FakeEntry, Token));
        GitReadException later = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(FakeEntry, Token));

        string reason = $"the header of the answer for '{FakeOid}' ran past 4096 bytes";
        Assert.StartsWith($"git cat-file --batch: {reason}", over.Message, StringComparison.Ordinal);
        Assert.Equal($"git cat-file --batch answers no further reads: {reason}", later.Message);
    }

    [Fact]
    public async Task AFailureMessage_CarriesTheTailOfGitsStderrAsync()
    {
        // The script says its piece on stderr, then floods stderr with 256 KiB more before exiting. The pump is a separate
        // reader and the message is only as complete as what it had taken when stdout ended; a pipe holds ~64 KiB, so the
        // script's flood cannot finish writing (and the script cannot exit) until the pump has drained past the first line.
        // The wait is the pipe's own back-pressure, not a clock.
        using GitObjectBatch batch = BatchOverFakeGit(
            "echo 'fatal: boom from the fake git' >&2\nhead -c 262144 /dev/zero | tr '\\000' x >&2\nexit 1\n");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(FakeEntry, Token));

        Assert.StartsWith(
            $"git cat-file --batch: the batch output ended before the answer for '{FakeOid}'; git said: fatal: boom from the fake git",
            ex.Message,
            StringComparison.Ordinal);
    }

    // ---- a disposed batch

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADisposedBatch_RefusesEveryReadAndDisposesTwiceQuietlyAsync(bool bytes)
    {
        string repository = await RepositoryWithAsync(("a.txt", "hello\n"));
        GitTreeEntry entry = await EntryOfAsync(repository, "a.txt");
        GitObjectBatch batch = new(repository, 100, 1000);
        Assert.Equal("hello\n", await batch.ReadBlobTextAsync(entry, Token));

        batch.Dispose();
        batch.Dispose();

        _ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await ReadAsync(batch, bytes, entry, Token));
    }

    [Fact]
    public async Task ABatchOnANonRepository_FailsClosedOnItsFirstReadAsync()
    {
        string notRepository = Path.Combine(_base, "plain");
        _ = Directory.CreateDirectory(notRepository);
        using GitObjectBatch batch = new(notRepository, 100, 1000);

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await batch.ReadBlobTextAsync(new GitTreeEntry("100644", GitTreeEntryType.Blob, Absent, 5, "a.txt"), Token));

        Assert.StartsWith("git cat-file --batch: ", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABatch_RefusesCapsThatCannotBeCaps()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new GitObjectBatch(_base, 0, 10));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new GitObjectBatch(_base, 10, 0));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new GitObjectBatch(_base, (long)int.MaxValue + 1, 10));
        _ = Assert.Throws<ArgumentNullException>(() => new GitObjectBatch(null!, 10, 10));
    }
}
