using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The msbuild evidence-source resolution: dotnet keeps the default record, msbuild replays the gate-owned binlog into the record and the
/// binlog is deleted afterwards whatever the replay did (0006 T5, condition 4). MSBuildLocator registers once per process; this assembly
/// registers it only here (the other binlog tests are refused before the locator runs), and a registration by an earlier replay in
/// the same process is accepted by the locator when it lies under the same trusted dotnet.
/// </summary>
public sealed class BinlogEvidenceTests : IClassFixture<RealBinlogFixture>, IDisposable
{
    private readonly RealBinlogFixture _fixture;
    private readonly string _run = Path.Combine(Path.GetTempPath(), "sy11a-lint-evidence-" + Guid.NewGuid().ToString("N"));
    private readonly List<ToolProblem> _problems = [];

    public BinlogEvidenceTests(RealBinlogFixture fixture)
    {
        _fixture = fixture;
        _ = Directory.CreateDirectory(_run);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_run, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string DefaultRecord => Path.Combine(_run, "build-evidence.json");

    private string BinlogPath => Path.Combine(_run, "msbuild-" + Guid.NewGuid().ToString("D") + ".binlog");

    // The newest SDK folder under the trusted dotnet's root: what `dotnet --version` prints there without a global.json pin.
    private static string NewestSdkFolderName()
    {
        string sdkRoot = Path.Combine(Path.GetDirectoryName(RealBinlogFixture.TrustedDotnet)!, "sdk");
        return Directory.GetDirectories(sdkRoot)
            .Select(directory => Path.GetFileName(directory))
            .OfType<string>()
            .Where(name => Version.TryParse(name.Split('-')[0], out _))
            .OrderByDescending(name => Version.Parse(name.Split('-')[0]))
            .First();
    }

    [Fact]
    public async Task Dotnet_IsTheDefaultRecordWithNoProblemAndTheBinlogFieldIsLeftAloneAsync()
    {
        string stray = BinlogPath;
        await File.WriteAllTextAsync(stray, "x", TestContext.Current.CancellationToken);

        string record = await BinlogEvidence.ResolveEvidenceRecordAsync(
            BuildTool.Dotnet, new BuildResult(0, string.Empty, stray), DefaultRecord, RealBinlogFixture.TrustedDotnet, _problems, sdkVersion: null, TestContext.Current.CancellationToken);

        Assert.Equal(DefaultRecord, record);
        Assert.Empty(_problems);
        Assert.True(File.Exists(stray));
    }

    [Fact]
    public async Task MsBuild_WithNoBinlogPath_IsASyBuildLogProblemAndTheDefaultRecordAsync()
    {
        string record = await BinlogEvidence.ResolveEvidenceRecordAsync(
            BuildTool.MsBuild, new BuildResult(1, "failed", BinlogPath: null), DefaultRecord, RealBinlogFixture.TrustedDotnet, _problems, sdkVersion: null, TestContext.Current.CancellationToken);

        Assert.Equal(DefaultRecord, record);
        ToolProblem problem = Assert.Single(_problems);
        Assert.Equal("SY-BUILDLOG", problem.Id);
        Assert.Contains("(null)", problem.Message, StringComparison.Ordinal);
        Assert.Contains("produced no binlog", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MsBuild_WithABinlogThatDoesNotExist_IsASyBuildLogProblemNamingThePathAsync()
    {
        string missing = BinlogPath;

        string record = await BinlogEvidence.ResolveEvidenceRecordAsync(
            BuildTool.MsBuild, new BuildResult(1, "failed", missing), DefaultRecord, RealBinlogFixture.TrustedDotnet, _problems, sdkVersion: null, TestContext.Current.CancellationToken);

        Assert.Equal(DefaultRecord, record);
        ToolProblem problem = Assert.Single(_problems);
        Assert.Equal("SY-BUILDLOG", problem.Id);
        Assert.Contains(missing, problem.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(DefaultRecord));
    }

    // Replays a fresh copy of the fixture's binlog in msbuild mode; the copy's path and the record the replay wrote.
    private async Task<(string Binlog, string Record)> ReplayACopyOfTheRealBinlogAsync()
    {
        string binlog = BinlogPath;
        _fixture.CopyTo(binlog);
        string record = await BinlogEvidence.ResolveEvidenceRecordAsync(
            BuildTool.MsBuild, new BuildResult(0, string.Empty, binlog), DefaultRecord, RealBinlogFixture.TrustedDotnet, _problems, sdkVersion: null, TestContext.Current.CancellationToken);
        return (binlog, record);
    }

    [Fact]
    public async Task MsBuild_WithARealBinlog_WritesTheRecordAddsNoProblemAndDeletesTheBinlogAsync()
    {
        (string binlog, string record) = await ReplayACopyOfTheRealBinlogAsync();

        Assert.Equal(DefaultRecord, record);
        Assert.Empty(_problems);
        Assert.True(File.Exists(record), "the replay wrote no record");
        string json = await File.ReadAllTextAsync(record, TestContext.Current.CancellationToken);
        Assert.Contains("Fixture.csproj", json, StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.False(File.Exists(binlog), "the binlog must be deleted after the replay");
    }

    // E1, msbuild half (#1246 ruling 1): the binary logger records the import events by itself (the fixture's build sets no
    // MSBUILDLOGIMPORTS), and the replay feeds them to the build logger, so the compiled entry names its evaluated imports
    // and the lint does not refuse it as a record with the import events off.
    [Fact]
    public async Task MsBuild_WithARealBinlog_TheCompiledEntryNamesTheFilesItsEvaluationImportedAsync()
    {
        (_, string record) = await ReplayACopyOfTheRealBinlogAsync();
        BuildEvidence? evidence = BuildEvidenceReader.Read(record, _problems);

        Assert.Empty(_problems);
        Assert.NotNull(evidence);
        BuildEvidenceProject compiled = Assert.Single(evidence.Projects, p => p.Tasks.Any(t => t.TaskName is "Csc"));
        Assert.EndsWith("Fixture.csproj", compiled.ProjectPath, StringComparison.Ordinal);
        IReadOnlyList<string> imported = EvidenceBuilder.ImportPaths(compiled.Imports);
        Assert.Contains(imported, i => string.Equals(Path.GetFileName(i), "Microsoft.CSharp.targets", StringComparison.Ordinal));
        Assert.Equal(imported.Count, imported.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task MsBuild_WithThePinnedSdkFolderName_WritesTheRecordAddsNoProblemAndDeletesTheBinlogAsync()
    {
        // The pin is matched against the SDK's folder name under the trusted root. MSBuildLocator registers once per process, so
        // when an earlier test registered first this checks that a matching pin keeps the replay working; when this test runs
        // first it is the registration itself that has to find the pinned folder.
        string binlog = BinlogPath;
        _fixture.CopyTo(binlog);

        string record = await BinlogEvidence.ResolveEvidenceRecordAsync(
            BuildTool.MsBuild, new BuildResult(0, string.Empty, binlog), DefaultRecord, RealBinlogFixture.TrustedDotnet, _problems, sdkVersion: NewestSdkFolderName(), TestContext.Current.CancellationToken);

        Assert.Equal(DefaultRecord, record);
        Assert.Empty(_problems);
        Assert.True(File.Exists(record), "the replay wrote no record");
        Assert.False(File.Exists(binlog), "the binlog must be deleted after the replay");
    }

    [Fact]
    public async Task MsBuild_WithACorruptBinlog_IsASyBuildLogProblemAndTheBinlogIsStillDeletedAsync()
    {
        string binlog = BinlogPath;
        await File.WriteAllTextAsync(binlog, "this is not a binary log", TestContext.Current.CancellationToken);

        string record = await BinlogEvidence.ResolveEvidenceRecordAsync(
            BuildTool.MsBuild, new BuildResult(0, string.Empty, binlog), DefaultRecord, RealBinlogFixture.TrustedDotnet, _problems, sdkVersion: null, TestContext.Current.CancellationToken);

        Assert.Equal(DefaultRecord, record);
        ToolProblem problem = Assert.Single(_problems);
        Assert.Equal("SY-BUILDLOG", problem.Id);
        Assert.Contains(binlog, problem.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(DefaultRecord));
        Assert.False(File.Exists(binlog), "the binlog must be deleted after a failed replay too");
    }

    [Fact]
    public async Task MsBuild_WithATrustedDotnetThatHasNoSdk_IsASyBuildLogProblemAndTheBinlogIsStillDeletedAsync()
    {
        string binlog = BinlogPath;
        _fixture.CopyTo(binlog);
        string noSdkRoot = Directory.CreateDirectory(Path.Combine(_run, "no-sdk-root")).FullName;
        string noSdk = Path.Combine(noSdkRoot, "dotnet");

        string record = await BinlogEvidence.ResolveEvidenceRecordAsync(
            BuildTool.MsBuild, new BuildResult(0, string.Empty, binlog), DefaultRecord, noSdk, _problems, sdkVersion: null, TestContext.Current.CancellationToken);

        Assert.Equal(DefaultRecord, record);
        ToolProblem problem = Assert.Single(_problems);
        Assert.Equal("SY-BUILDLOG", problem.Id);
        Assert.False(File.Exists(binlog), "the binlog must be deleted after a refused replay too");
    }

    [Fact]
    public async Task MsBuild_WhenTheRunIsCancelled_PropagatesAndStillDeletesTheBinlogAsync()
    {
        string binlog = BinlogPath;
        _fixture.CopyTo(binlog);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await BinlogEvidence.ResolveEvidenceRecordAsync(
                BuildTool.MsBuild, new BuildResult(0, string.Empty, binlog), DefaultRecord, RealBinlogFixture.TrustedDotnet, _problems, sdkVersion: null, cts.Token));

        Assert.Empty(_problems);
        Assert.False(File.Exists(binlog), "the binlog must be deleted when the replay is cancelled");
    }
}
