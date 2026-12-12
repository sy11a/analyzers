using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sy11a.Docs.Repository;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The docs gate's git client after N13 slice C: a failure carries the typed kind of its breach (<see cref="GitReadBreachKind"/>)
/// rather than words a caller would have to read, the stderr it reports is the runner's escaped text (m6), and the batch of
/// <c>cat-file --batch</c> rides the bounded runner (m8) - its ids go to git through the runner's stdin writer, and a batch
/// that hangs on a FIFO at the alternates of the object store is refused at the deadline instead of holding the gate. The read
/// is two runs (#781): the size check <c>cat-file --batch-check</c> of every id first, then <c>cat-file --batch</c> of the kept
/// blobs alone, in groups of at most four mebibytes, so the stand-in answers by its arguments. Seen
/// through a stand-in <c>git</c> on the <c>PATH</c>, and through the real git for the FIFO. The <c>PATH</c> is process wide
/// and is put back. POSIX shell only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitCliTypedFailureTests : IDisposable
{
    private const string Absent = "0123456789abcdef0123456789abcdef01234567";

    private const string Other = "fedcba9876543210fedcba9876543210fedcba98";

    private const int FourMebibytes = 4 * 1024 * 1024;

    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-docs-gitcli-typed-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        OwnershipReadSeam.Reset();
        Environment.SetEnvironmentVariable("PATH", _path);
        PlantedGit.RemoveQuietly(_base);
    }

    // The stand-in is the only entry of the PATH, answered as root-owned when `rootOwned`, refused as the user-owned
    // script it is when not.
    private async Task<GitCli> PlantAsync(string script, bool rootOwned = true)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in git is a POSIX shell script");
        string repository = PlantedGit.CreateRepository(_base);
        string bin = Path.Combine(_base, "bin");
        _ = await PlantedGit.PlantAsync(bin, "#!/bin/sh\nPATH=/usr/bin:/bin\nexport PATH\n" + script + "\n", Token);
        Environment.SetEnvironmentVariable("PATH", bin);
        if (rootOwned)
        {
            OwnershipReadSeam.SetRootOwned();
        }

        return new GitCli(repository);
    }

    private static string Decode(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    // The decode of a caller that throws `failure` on its `call`-th blob and decodes the others.
    private static Func<byte[], string> DecodeThrowingAt(int call, Exception failure)
    {
        int decoded = 0;
        return bytes => ++decoded == call ? throw failure : Decode(bytes);
    }

    // The log of the stand-in of SizedBlobs: one line per start (`check` or `batch`), and one `ask <id>` per id a batch reads.
    private string Log => Path.Combine(_base, "starts");

    // The stand-in of the two runs over ids that name their size (`<size>-<name>`): the size check answers each id as a blob
    // of that size, the batch with the header and as many bytes of `a`, the way git answers. Every start and every id a batch
    // reads goes to the log.
    private string SizedBlobs()
    {
        return "log='" + Log + "'\n"
                + "case \" $* \" in\n"
                + "*' --batch-check '*) echo check >> \"$log\"\n"
                + "  while read id; do printf '%s blob %s\\n' \"$id\" \"${id%-*}\"; done ;;\n"
                + "*) echo batch >> \"$log\"\n"
                + "  while read id; do\n"
                + "    echo \"ask $id\" >> \"$log\"\n"
                + "    printf '%s blob %s\\n' \"$id\" \"${id%-*}\"\n"
                + "    head -c \"${id%-*}\" /dev/zero | tr '\\0' a\n"
                + "    echo\n"
                + "  done ;;\n"
                + "esac";
    }

    private static string[] Starts(string[] log) => [.. log.Where(line => !line.StartsWith("ask ", StringComparison.Ordinal))];

    private static string[] Asked(string[] log)
        => [.. log.Where(line => line.StartsWith("ask ", StringComparison.Ordinal)).Select(line => line["ask ".Length..])];

    // The text of the stand-in's blob of an id that names its size: as many `a` as the size.
    private static string SizedText(string id) => new('a', int.Parse(id.Split('-')[0], CultureInfo.InvariantCulture));

    // The stderr every report must escape: a control character, a backtick, a backslash, a spelled escape and a newline.
    private const string NastyStderr = "printf 'bad\\001tick`slash\\\\lit\\\\u000A\\nforged: line\\n' >&2";

    private const string EscapedStderr = @"bad\u0001tick\u0060slash\\lit\\u000A\u000Aforged: line";

    [Fact]
    public async Task AFailingGit_ReportsItsStderrEscapedAndTheExitCodeKindAsync()
    {
        GitCli git = await PlantAsync(NastyStderr + "\nexit 3");

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(async () => await git.RunAsync(["rev-parse", "HEAD"], Token));

        Assert.Equal(3, exception.ExitCode);
        Assert.Equal(GitReadBreachKind.ExitCode, exception.Kind);
        Assert.Equal(EscapedStderr, exception.StandardError);
        Assert.EndsWith(": " + EscapedStderr, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedGit_IsTheStartFailureKindAsync()
    {
        GitCli git = await PlantAsync("echo started", rootOwned: false);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(async () => await git.RunAsync(["rev-parse", "HEAD"], Token));

        Assert.Equal(GitReadBreachKind.StartFailure, exception.Kind);
        Assert.Null(exception.ExitCode);
    }

    [Fact]
    public async Task AWorkingDirectoryThatIsNotThere_IsTheStartFailureKindAsync()
    {
        GitCli git = new(Path.Combine(_base, "gone"));

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await git.ReadBlobsAsync([Absent], 1000, bytes => Decode(bytes), Token));

        Assert.Equal(GitReadBreachKind.StartFailure, exception.Kind);
        Assert.Contains("does not exist", exception.Message, StringComparison.Ordinal);
    }

    // The stand-in of the two runs of a read (#781): the size check (`cat-file --batch-check`) answers each id with what
    // `checkAnswer` prints, the batch (`cat-file --batch`) each id with the header and the bytes of the 2-byte blob `hi`.
    private static string CheckThenBatch(string checkAnswer)
    {
        return "case \" $* \" in\n"
                + "*' --batch-check '*) " + checkAnswer + " ;;\n"
                + "*) while read id; do printf '%s blob 2\\nhi\\n' \"$id\"; done ;;\n"
                + "esac";
    }

    [Fact]
    public async Task ReadBlobsAsync_TheIdsGoToGitOnItsStdinAndTheAnswersAreParsedAsync()
    {
        GitCli git = await PlantAsync(CheckThenBatch("while read id; do printf '%s blob 2\\n' \"$id\"; done"));

        IReadOnlyList<string?> blobs = await git.ReadBlobsAsync([Absent, new string('b', 40)], 1000, bytes => Decode(bytes), Token);

        string?[] expected = ["hi", "hi"];
        Assert.Equal(expected, blobs);
    }

    [Fact]
    public async Task ReadBlobsAsync_NoIds_StartsNoGitAsync()
    {
        string marker = Path.Combine(_base, "started");
        GitCli git = await PlantAsync(": > '" + marker + "'");

        IReadOnlyList<string?> blobs = await git.ReadBlobsAsync([], 1000, bytes => Decode(bytes), Token);

        Assert.Empty(blobs);
        Assert.False(File.Exists(marker), "a git started for an empty batch");
    }

    [Fact]
    public async Task ReadBlobsAsync_AFailingGit_ReportsItsStderrEscapedAndTheExitCodeKindAsync()
    {
        GitCli git = await PlantAsync("cat > /dev/null\n" + NastyStderr + "\nexit 128");

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await git.ReadBlobsAsync([Absent], 1000, bytes => Decode(bytes), Token));

        Assert.Equal(128, exception.ExitCode);
        Assert.Equal(GitReadBreachKind.ExitCode, exception.Kind);
        Assert.Equal(EscapedStderr, exception.StandardError);
    }

    [Fact]
    public async Task ReadBlobsAsync_AnAnswerInNoKnownForm_IsTheNoneKindAsync()
    {
        GitCli git = await PlantAsync("cat > /dev/null\necho 'nothing like an answer'");

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await git.ReadBlobsAsync([Absent], 1000, bytes => Decode(bytes), Token));

        Assert.Equal(GitReadBreachKind.None, exception.Kind);
        Assert.Null(exception.ExitCode);
    }

    // A size check that answers in no known form, for the ids [Absent, Other]: too few fields, a size that is no number, a
    // negative size, an answer that names another id, fewer answers than ids and more. The read fails in the size check, as
    // the failure of an answer in no known form, and no batch is asked for (the batch of the stand-in would answer).
    [Theory]
    [InlineData("while read id; do printf '%s blob\\n' \"$id\"; done", "held an answer in no known form: " + Absent + " blob.")]
    [InlineData("while read id; do printf '%s blob two\\n' \"$id\"; done", "held an answer in no known form: " + Absent + " blob two.")]
    [InlineData("while read id; do printf '%s blob -2\\n' \"$id\"; done", "held an answer in no known form: " + Absent + " blob -2.")]
    [InlineData("while read id; do printf 'x%s blob 2\\n' \"$id\"; done", "held an answer in no known form: x" + Absent + " blob 2.")]
    [InlineData("read id; printf '%s blob 2\\n' \"$id\"; cat > /dev/null", "ended before the answer to '" + Other + "'.")]
    [InlineData("while read id; do printf '%s blob 2\\n' \"$id\"; done; echo extra", "held an answer no id asked for.")]
    public async Task ReadBlobsAsync_ASizeCheckAnswerInNoKnownForm_IsTheNoneKindOfTheSizeCheckAsync(string checkAnswer, string reason)
    {
        GitCli git = await PlantAsync(CheckThenBatch(checkAnswer));

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await git.ReadBlobsAsync([Absent, Other], 1000, bytes => Decode(bytes), Token));

        Assert.Equal(GitReadBreachKind.None, exception.Kind);
        Assert.Null(exception.ExitCode);
        Assert.Equal(["cat-file", "--batch-check"], exception.Arguments, StringComparer.Ordinal);
        Assert.EndsWith("the size check of git " + reason, exception.Message, StringComparison.Ordinal);
    }

    // Only the blobs at or under the bound are asked for their bytes (#781): the blob of 5,000 bytes and the one a byte above
    // the bound are null in their places and never reach the batch, the blob at the bound is read.
    [Fact]
    public async Task ReadBlobsAsync_ABlobAboveTheBoundIsNeverAskedForItsBytesAsync()
    {
        GitCli git = await PlantAsync(SizedBlobs());

        IReadOnlyList<string?> blobs = await git.ReadBlobsAsync(["2-a", "5000-b", "1000-c", "1001-d", "3-e"], 1000, bytes => Decode(bytes), Token);
        string[] log = await File.ReadAllLinesAsync(Log, Token);

        string?[] expected = ["aa", null, new string('a', 1000), null, "aaa"];
        Assert.Equal(expected, blobs);
        Assert.Equal(["check", "batch"], Starts(log), StringComparer.Ordinal);
        Assert.Equal(["2-a", "1000-c", "3-e"], Asked(log), StringComparer.Ordinal);
    }

    // The kept blobs are asked for in groups of at most four mebibytes, one batch per group, in the order of the ids: three
    // blobs of 3 MiB are three groups, 1 MiB and 1 MiB share a group and the 3 MiB after them start the next, three small
    // blobs are one group.
    [Theory]
    [InlineData(3, "3145728-a", "3145728-b", "3145728-c")]
    [InlineData(2, "1048576-a", "1048576-b", "3145728-c")]
    [InlineData(1, "1-a", "2-b", "3-c")]
    public async Task ReadBlobsAsync_TheKeptBlobsAreReadInGroupsOfAtMostFourMebibytesInTheirOrderAsync(int groups, params string[] ids)
    {
        GitCli git = await PlantAsync(SizedBlobs());

        IReadOnlyList<string?> blobs = await git.ReadBlobsAsync(ids, FourMebibytes, bytes => Decode(bytes), Token);
        string[] log = await File.ReadAllLinesAsync(Log, Token);

        string?[] expected = [.. ids.Select(id => SizedText(id))];
        string[] starts = ["check", .. Enumerable.Repeat("batch", groups)];
        Assert.Equal(expected, blobs);
        Assert.Equal(starts, Starts(log), StringComparer.Ordinal);
        Assert.Equal(ids, Asked(log), StringComparer.Ordinal);
    }

    // What the decode throws - the bound of a caller - ends the call before the next group is asked for: the decode throws on
    // the blob of the second group of three, the exception travels on as it was thrown, and no third batch starts.
    [Fact]
    public async Task ReadBlobsAsync_WhatTheDecodeThrowsEndsTheCallBeforeTheNextGroupIsAskedForAsync()
    {
        GitCli git = await PlantAsync(SizedBlobs());
        InvalidOperationException bound = new("the bound of the caller");

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await git.ReadBlobsAsync(["3145728-a", "3145728-b", "3145728-c"], FourMebibytes, DecodeThrowingAt(2, bound), Token));

        Assert.Same(bound, thrown);
        Assert.Equal(["check", "batch", "batch"], Starts(await File.ReadAllLinesAsync(Log, Token)), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ReadBlobsAsync_AFifoAtTheAlternatesOfTheObjectStore_IsRefusedAtTheDeadlineNotAHangAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a FIFO is a POSIX file");
        string repository = Directory.CreateDirectory(Path.Combine(_base, "fifo-repo")).FullName;
        GitCli git = new(repository);
        _ = await git.RunAsync(["init", "--quiet"], Token);
        string info = Directory.CreateDirectory(Path.Combine(repository, ".git", "objects", "info")).FullName;
        await MakeFifoAsync(Path.Combine(info, "alternates"));

        GitCliException exception = await RefusedWithinAsync(git, TimeSpan.FromSeconds(90));

        Assert.Equal(GitReadBreachKind.Timeout, exception.Kind);
        Assert.Contains("timed out", exception.Message, StringComparison.Ordinal);
    }

    // The batch on the thread pool, bounded: a batch that hangs fails the row instead of holding the test.
    private static async Task<GitCliException> RefusedWithinAsync(GitCli git, TimeSpan bound)
    {
        Task<IReadOnlyList<string?>> read = Task.Run(
            async () => await git.ReadBlobsAsync([Absent], 1000, bytes => Decode(bytes), Token),
            Token);
        GitCliException? failure = null;
        try
        {
            // A batch that hangs ends here in a TimeoutException; a batch that answers leaves the failure null.
            _ = await read.WaitAsync(bound, TimeProvider.System, Token);
        }
        catch (GitCliException ex)
        {
            failure = ex;
        }

        Assert.NotNull(failure);
        return failure;
    }

    private static async Task MakeFifoAsync(string path)
    {
        ProcessStartInfo startInfo = new("/usr/bin/mkfifo") { UseShellExecute = false };
        startInfo.ArgumentList.Add(path);
        using Process process = new() { StartInfo = startInfo };
        _ = process.Start();
        await process.WaitForExitAsync(Token);
        Assert.Equal(0, process.ExitCode);
    }
}
