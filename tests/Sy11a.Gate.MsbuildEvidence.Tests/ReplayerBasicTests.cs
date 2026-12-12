using System.IO.Compression;

namespace Sy11a.Gate.MsbuildEvidence.Tests;

// All Replayer tests share one class (xunit runs the tests of a class one after another):
// MSBuildLocator registers once per process, and the first replay call registers it.
public sealed class ReplayerBasicTests
{
    private const string TooNewMessage = "binlog format is newer than this reader";
    private const string UpgradeAdvice = "update the .NET SDK and sy11a-lint";

    [Fact]
    public async Task Replay_WithAnEmptyBinlogPath_IsRefusedAsync()
    {
        _ = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Replayer.ReplayAsync(string.Empty, "/r.json", "/d/dotnet", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Replay_WithANullBinlogPath_IsRefusedAsync()
    {
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await Replayer.ReplayAsync(null!, "/r.json", "/d/dotnet", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Replay_WithAnEmptyRecordPath_IsRefusedAsync()
    {
        _ = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Replayer.ReplayAsync("/b.binlog", string.Empty, "/d/dotnet", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Replay_WithAnEmptyDotnetPath_IsRefusedAsync()
    {
        _ = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Replayer.ReplayAsync("/b.binlog", "/r.json", string.Empty, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Replay_OfABinlogWhoseFormatIsNewerThanTheReader_IsASyBuildLogProblemAsync()
    {
        using TempDirectory dir = new();
        string binlog = dir.Combine("forged.binlog");
        WriteGzip(binlog, writer =>
        {
            writer.Write(9999); // file format version
            writer.Write(9999); // minimum reader version
        });
        string record = dir.Combine("build-evidence.json");

        ReplayerOutcome outcome = await Replayer.ReplayAsync(binlog, record, TrustedDotnet.Resolve(), TestContext.Current.CancellationToken);

        Assert.False(outcome.IsSuccess);
        Assert.Null(outcome.EvidenceRecordPath);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SY-BUILDLOG", outcome.Problem.Id);
        Assert.Contains(TooNewMessage, outcome.Problem.Message, StringComparison.Ordinal);
        Assert.Contains(UpgradeAdvice, outcome.Problem.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(record));
    }

    [Fact]
    public async Task Replay_OfATruncatedBinlog_IsASyBuildLogProblemThatIsNotTheTooNewOneAsync()
    {
        using TempDirectory dir = new();
        string binlog = dir.Combine("truncated.binlog");
        WriteGzip(binlog, writer => writer.Write((byte)1)); // not even a whole int32

        ReplayerOutcome outcome = await Replayer.ReplayAsync(binlog, dir.Combine("r.json"), TrustedDotnet.Resolve(), TestContext.Current.CancellationToken);

        AssertCorruptProblem(outcome);
    }

    [Fact]
    public async Task Replay_OfAFileThatIsNotGzip_IsASyBuildLogProblemThatIsNotTheTooNewOneAsync()
    {
        using TempDirectory dir = new();
        string binlog = dir.Combine("garbage.binlog");
        await File.WriteAllTextAsync(binlog, "this is not a binary log", TestContext.Current.CancellationToken);

        ReplayerOutcome outcome = await Replayer.ReplayAsync(binlog, dir.Combine("r.json"), TrustedDotnet.Resolve(), TestContext.Current.CancellationToken);

        AssertCorruptProblem(outcome);
    }

    [Fact]
    public async Task Replay_OfAMissingBinlog_IsASyBuildLogProblemThatIsNotTheTooNewOneAsync()
    {
        using TempDirectory dir = new();

        ReplayerOutcome outcome = await Replayer.ReplayAsync(dir.Combine("absent.binlog"), dir.Combine("r.json"), TrustedDotnet.Resolve(), TestContext.Current.CancellationToken);

        AssertCorruptProblem(outcome);
    }

    [Fact]
    public async Task Replay_WithATrustedDotnetWhoseRootHoldsNoSdk_IsRefusedAsync()
    {
        // No SDK lies under the (empty) trusted root: the setup refuses, whether the
        // locator is still unregistered ("none was found") or already registered by an
        // earlier test (registered, but not under that root). Both messages name the
        // cause; neither registers anything, so the process-wide registration of the
        // other tests is untouched.
        using TempDirectory dir = new();
        string fakeDotnet = dir.Combine("dotnet");
        await File.WriteAllTextAsync(fakeDotnet, string.Empty, TestContext.Current.CancellationToken);
        string binlog = dir.Combine("x.binlog");
        await File.WriteAllTextAsync(binlog, "x", TestContext.Current.CancellationToken);

        ReplayerOutcome outcome = await Replayer.ReplayAsync(binlog, dir.Combine("r.json"), fakeDotnet, TestContext.Current.CancellationToken);

        Assert.False(outcome.IsSuccess);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SY-BUILDLOG", outcome.Problem.Id);
        Assert.True(
            outcome.Problem.Message.Contains("msbuild mode needs an installed .NET SDK", StringComparison.Ordinal)
            || outcome.Problem.Message.Contains("MSBuild was registered by someone else", StringComparison.Ordinal),
            outcome.Problem.Message);
        Assert.Contains(dir.Path, outcome.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replay_WithADotnetPathWithADotDotSegment_IsRefusedAsync()
    {
        ReplayerOutcome outcome = await Replayer.ReplayAsync("/b.binlog", "/r.json", "/usr/../usr/bin/dotnet", TestContext.Current.CancellationToken);

        Assert.False(outcome.IsSuccess);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SY-BUILDLOG", outcome.Problem.Id);
        Assert.Contains("'.' or '..' segment", outcome.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replay_WithADotnetPathThatHasNoParentDirectory_IsASyBuildLogProblemAsync()
    {
        ReplayerOutcome outcome = await Replayer.ReplayAsync("/b.binlog", "/r.json", "dotnet", TestContext.Current.CancellationToken);

        Assert.False(outcome.IsSuccess);
        Assert.Null(outcome.EvidenceRecordPath);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SY-BUILDLOG", outcome.Problem.Id);
        Assert.Contains("has no parent directory", outcome.Problem.Message, StringComparison.Ordinal);
        Assert.Contains("'dotnet'", outcome.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replay_WithACancelledToken_PropagatesTheCancellationInsteadOfAProblemAsync()
    {
        using TempDirectory dir = new();
        string binlog = dir.Combine("x.binlog");
        await File.WriteAllTextAsync(binlog, "x", TestContext.Current.CancellationToken);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await Replayer.ReplayAsync(binlog, dir.Combine("r.json"), TrustedDotnet.Resolve(), cts.Token));

        Assert.False(File.Exists(dir.Combine("r.json")));
    }

    private static void AssertCorruptProblem(ReplayerOutcome outcome)
    {
        Assert.False(outcome.IsSuccess);
        Assert.Null(outcome.EvidenceRecordPath);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SY-BUILDLOG", outcome.Problem.Id);
        Assert.DoesNotContain(TooNewMessage, outcome.Problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(UpgradeAdvice, outcome.Problem.Message, StringComparison.Ordinal);
    }

    private static void WriteGzip(string path, Action<BinaryWriter> write)
    {
        using FileStream file = File.Create(path);
        using GZipStream gzip = new(file, CompressionLevel.Fastest);
        using BinaryWriter writer = new(gzip);
        write(writer);
    }
}
