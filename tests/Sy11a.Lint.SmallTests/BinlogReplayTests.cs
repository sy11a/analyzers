using Sy11a.Gate;
using Sy11a.Gate.MsbuildEvidence;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The adapter to the binlog replay project: failures come back as SY-BUILDLOG problems. The pipeline folds a problem
/// with that id into the evidence problems (exit 2, no retry, <c>BuildRetry.AnyEvidenceProblem</c> matches on the id).
/// </summary>
public sealed class BinlogReplayTests
{
    [Fact]
    public async Task Replay_WithATrustedDotnetThatHasNoSdk_IsASyBuildLogProblemAsync()
    {
        // A replay with a bogus trusted dotnet is refused by the locator setup before any
        // MSBuild type is touched, so this test needs no SDK and does not register the locator. The golden and
        // format-version tests live in Sy11a.Gate.MsbuildEvidence.Tests.
        string binlog = Path.Combine(Path.GetTempPath(), "run", "msbuild-x.binlog");
        string dotnet = Path.Combine(Path.GetTempPath(), "no-such-root-" + Guid.NewGuid().ToString("N"), "dotnet");

        MsbuildEvidence.MsbuildEvidenceResult result = await MsbuildEvidence.ReplayAsync(
            binlog, Path.Combine(Path.GetTempPath(), "run", "build-evidence.json"), dotnet, sdkVersion: null, TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.Null(result.EvidenceRecordPath);
        Assert.NotNull(result.Problem);
        Assert.Equal("SY-BUILDLOG", result.Problem.Id);
        // BinlogEvidenceTests may have registered the locator in this process first; then the refusal reads "registered by someone else".
        Assert.True(
            result.Problem.Message.Contains("msbuild mode needs an installed .NET SDK", StringComparison.Ordinal)
            || result.Problem.Message.Contains("MSBuild was registered by someone else", StringComparison.Ordinal),
            result.Problem.Message);
    }

    [Fact]
    public void ProblemId_IsTheBuildEvidenceReadersSoThePipelineTreatsItAsAnEvidenceProblem()
    {
        Assert.Equal(BuildEvidenceReader.ProblemId, MsbuildEvidence.ProblemId);
        Assert.Equal("SY-BUILDLOG", MsbuildEvidence.ProblemId);
    }

    [Fact]
    public async Task Replay_WithAnEmptyPath_IsRefusedAsync()
        => _ = await Assert.ThrowsAsync<ArgumentException>(async () => await MsbuildEvidence.ReplayAsync(string.Empty, "/r.json", "/d/dotnet", sdkVersion: null, TestContext.Current.CancellationToken));

    [Fact]
    public async Task Replay_WithANullPath_IsRefusedAsync()
        => _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await MsbuildEvidence.ReplayAsync(null!, "/r.json", "/d/dotnet", sdkVersion: null, TestContext.Current.CancellationToken));

    [Fact]
    public async Task Replay_WithAnEmptyRecordPath_IsRefusedAsync()
        => _ = await Assert.ThrowsAsync<ArgumentException>(async () => await MsbuildEvidence.ReplayAsync("/b.binlog", string.Empty, "/d/dotnet", sdkVersion: null, TestContext.Current.CancellationToken));

    [Fact]
    public async Task Replay_WithAnEmptyDotnetPath_IsRefusedAsync()
        => _ = await Assert.ThrowsAsync<ArgumentException>(async () => await MsbuildEvidence.ReplayAsync("/b.binlog", "/r.json", string.Empty, sdkVersion: null, TestContext.Current.CancellationToken));

    [Fact]
    public void Success_CarriesTheRecordPathAndNoProblem()
    {
        MsbuildEvidence.MsbuildEvidenceResult result = MsbuildEvidence.MsbuildEvidenceResult.Success("/run/build-evidence.json");

        Assert.True(result.IsSuccess);
        Assert.Equal("/run/build-evidence.json", result.EvidenceRecordPath);
        Assert.Null(result.Problem);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void FromOutcome_ASuccessWithoutARecordPath_FailsClosedAsASyBuildLogProblem(string? recordPath)
    {
        ReplayerOutcome outcome = new(IsSuccess: true, EvidenceRecordPath: recordPath, Problem: null);

        MsbuildEvidence.MsbuildEvidenceResult result = MsbuildEvidence.FromOutcome(outcome);

        Assert.False(result.IsSuccess);
        Assert.Null(result.EvidenceRecordPath);
        Assert.NotNull(result.Problem);
        Assert.Equal(MsbuildEvidence.ProblemId, result.Problem.Id);
        Assert.Contains("success without an evidence record path", result.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FromOutcome_ASuccessWithARecordPath_CarriesThatPath()
    {
        MsbuildEvidence.MsbuildEvidenceResult result = MsbuildEvidence.FromOutcome(ReplayerOutcome.Success("/run/build-evidence.json"));

        Assert.True(result.IsSuccess);
        Assert.Equal("/run/build-evidence.json", result.EvidenceRecordPath);
        Assert.Null(result.Problem);
    }

    [Fact]
    public void FromOutcome_AFailure_CarriesTheSameProblem()
    {
        ToolProblem problem = new("SY-BUILDLOG", "SY-BUILDLOG: could not read binlog");

        MsbuildEvidence.MsbuildEvidenceResult result = MsbuildEvidence.FromOutcome(ReplayerOutcome.Failure(problem));

        Assert.False(result.IsSuccess);
        Assert.Null(result.EvidenceRecordPath);
        Assert.Same(problem, result.Problem);
    }

    [Fact]
    public void FromOutcome_ANullOutcome_IsRefused()
        => _ = Assert.Throws<ArgumentNullException>(() => MsbuildEvidence.FromOutcome(null!));
}
