using Sy11a.Docs.Repository;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The read of blobs over a stand-in <c>git</c> (#1246 items 4, 5 and 6): the whole call runs under one deadline that the
/// size check and every group share, so a call whose deadline ran out is the typed timeout before the next group starts -
/// N groups cannot take N times the deadline of a run; a batch answer that is not the blob of the size its size check named
/// is refused, not read; and a byte after the last answer of a batch is refused too. The deadline runs on a clock the row
/// drives (a manual <see cref="TimeProvider"/>, moved by the decode of the first blob), so no row waits for a real deadline.
/// The <c>PATH</c> is process wide and is put back. POSIX shell only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitCliReadDeadlineTests : IDisposable
{
    private const int FourMebibytes = 4 * 1024 * 1024;

    private const string Id = "0123456789abcdef0123456789abcdef01234567";

    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-docs-gitcli-deadline-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        OwnershipReadSeam.Reset();
        Environment.SetEnvironmentVariable("PATH", _path);
        PlantedGit.RemoveQuietly(_base);
    }

    // The log of the stand-in: one line per start (`check` or `batch`).
    private string Log => Path.Combine(_base, "starts");

    // The stand-in as the only entry of the PATH, answered as root-owned; the client reads with the clock given.
    private async Task<GitCli> PlantAsync(string script, TimeProvider time)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in git is a POSIX shell script");
        string repository = PlantedGit.CreateRepository(_base);
        string bin = Path.Combine(_base, "bin");
        _ = await PlantedGit.PlantAsync(bin, "#!/bin/sh\nPATH=/usr/bin:/bin\nexport PATH\n" + script + "\n", Token);
        Environment.SetEnvironmentVariable("PATH", bin);
        OwnershipReadSeam.SetRootOwned();
        return new GitCli(repository, time);
    }

    // The stand-in of the two runs: the size check answers each id with what `check` prints, the batch each id with what
    // `batch` prints; every start goes to the log.
    private string CheckThenBatch(string check, string batch)
    {
        return "log='" + Log + "'\n"
                + "case \" $* \" in\n"
                + "*' --batch-check '*) echo check >> \"$log\"\n  " + check + " ;;\n"
                + "*) echo batch >> \"$log\"\n  " + batch + " ;;\n"
                + "esac";
    }

    // The stand-in over ids that name their size (`<size>-<name>`): the check answers each as a blob of that size, the batch
    // with the header and as many bytes of `a`, the way git answers.
    private string SizedBlobs()
    {
        return CheckThenBatch(
            "while read id; do printf '%s blob %s\\n' \"$id\" \"${id%-*}\"; done",
            "while read id; do printf '%s blob %s\\n' \"$id\" \"${id%-*}\"; head -c \"${id%-*}\" /dev/zero | tr '\\0' a; echo; done");
    }

    // ---- one deadline for the whole call

    [Fact]
    public async Task ReadBlobsAsync_ADeadlineSpentByTheFirstGroup_IsTheTypedTimeoutBeforeTheNextGroupStartsAsync()
    {
        ManualClock clock = new();
        GitCli git = await PlantAsync(SizedBlobs(), clock);

        // Three blobs of 3 MiB are three groups; the decode of the first blob moves the clock past the deadline of the call.
        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await git.ReadBlobsAsync(
                ["3145728-a", "3145728-b", "3145728-c"],
                FourMebibytes,
                bytes =>
                {
                    clock.Advance(TimeSpan.FromMinutes(5));
                    return bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                },
                Token));

        Assert.Equal(GitReadBreachKind.Timeout, exception.Kind);
        Assert.Null(exception.ExitCode);
        Assert.Equal(["cat-file", "--batch"], exception.Arguments, StringComparer.Ordinal);
        Assert.Contains("timed out", exception.Message, StringComparison.Ordinal);
        Assert.Equal(["check", "batch"], await File.ReadAllLinesAsync(Log, Token), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ReadBlobsAsync_ADeadlineThatHoldsForEveryGroup_ReadsThemAllAsync()
    {
        ManualClock clock = new();
        GitCli git = await PlantAsync(SizedBlobs(), clock);

        // Each decode moves the clock by ten seconds: three groups are thirty seconds of the call's deadline.
        IReadOnlyList<string?> blobs = await git.ReadBlobsAsync(
            ["3145728-a", "3145728-b", "3145728-c"],
            FourMebibytes,
            bytes =>
            {
                clock.Advance(TimeSpan.FromSeconds(10));
                return bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
            },
            Token);

        string?[] expected = ["3145728", "3145728", "3145728"];
        Assert.Equal(expected, blobs);
        Assert.Equal(["check", "batch", "batch", "batch"], await File.ReadAllLinesAsync(Log, Token), StringComparer.Ordinal);
    }

    // ---- the answer of the batch is the blob its check named

    [Fact]
    public async Task ReadBlobsAsync_ABatchAnswerOfAnotherSizeThanItsCheck_IsRefusedNotReadAsync()
    {
        GitCli git = await PlantAsync(
            CheckThenBatch(
                "while read id; do printf '%s blob 2\\n' \"$id\"; done",
                "while read id; do printf '%s blob 3\\nabc\\n' \"$id\"; done"),
            TimeProvider.System);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await git.ReadBlobsAsync([Id], 1000, bytes => System.Text.Encoding.UTF8.GetString(bytes), Token));

        Assert.Equal(GitReadBreachKind.None, exception.Kind);
        Assert.Equal(["cat-file", "--batch"], exception.Arguments, StringComparer.Ordinal);
        Assert.Contains("is not the blob of 2 bytes its size check named", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadBlobsAsync_ABatchAnswerThatIsNoLongerABlob_IsRefusedNotReadAsync()
    {
        GitCli git = await PlantAsync(
            CheckThenBatch(
                "while read id; do printf '%s blob 2\\n' \"$id\"; done",
                "while read id; do printf '%s tree 2\\nhi\\n' \"$id\"; done"),
            TimeProvider.System);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await git.ReadBlobsAsync([Id], 1000, bytes => System.Text.Encoding.UTF8.GetString(bytes), Token));

        Assert.Equal(GitReadBreachKind.None, exception.Kind);
        Assert.Contains("is not the blob of 2 bytes its size check named", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadBlobsAsync_BytesAfterTheLastAnswerOfABatch_AreRefusedAsync()
    {
        GitCli git = await PlantAsync(
            CheckThenBatch(
                "while read id; do printf '%s blob 2\\n' \"$id\"; done",
                "while read id; do printf '%s blob 2\\nhi\\n' \"$id\"; done; echo 'no id asked for this'"),
            TimeProvider.System);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await git.ReadBlobsAsync([Id], 1000, bytes => System.Text.Encoding.UTF8.GetString(bytes), Token));

        Assert.Equal(GitReadBreachKind.None, exception.Kind);
        Assert.Equal(["cat-file", "--batch"], exception.Arguments, StringComparer.Ordinal);
        Assert.EndsWith("held bytes after the last answer, which no id asked for.", exception.Message, StringComparison.Ordinal);
    }

    // A clock the row moves by hand: the timestamps are ticks, and nothing moves them but Advance.
    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public void Advance(TimeSpan by) => _ = Interlocked.Add(ref _ticks, by.Ticks);
    }
}
