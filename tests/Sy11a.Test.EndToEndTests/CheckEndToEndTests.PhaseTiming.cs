using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sy11a.Gate;
using Sy11a.Lint.Tests;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// #1368 C8 end to end: `sy11a-test check` with SY11A_PHASE_TIMINGS=1 writes its phase lines to stderr, and the SARIF is the
/// bytes a run with the switch off writes; a default run's stderr has no phase line.
/// </summary>
public sealed partial class CheckEndToEndTests
{
    private static readonly string[] _testPhases = ["restore", "graph", "build", "tests"];

    [Fact]
    public async Task Affected_run_with_phase_timings_writes_the_phase_lines_and_the_same_sarifAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        await _repo.ResetAsync();
        _repo.Write(GateRepoFixture.SmallTest, PassingSmallTest);
        await _repo.CommitBaselineAsync();
        _repo.Append(GateRepoFixture.LibSource);
        await _repo.CommitChangeAsync();

        // The first run builds; the two compared runs then see the same tree and the same up-to-date outputs.
        CheckRun warm = await GateToolHarness.RunAsync(PhaseRun(string.Empty));
        CheckRun on = await GateToolHarness.RunAsync(PhaseRun("1"));
        CheckRun off = await GateToolHarness.RunAsync(PhaseRun(string.Empty));

        Assert.True(warm.ExitCode is 0, warm.Describe());
        Assert.True(on.ExitCode is 0, on.Describe());
        Assert.True(off.ExitCode is 0, off.Describe());
        PhaseLines.AssertOnlyWithTheSwitch(on.Error, off.Error, _testPhases);
        Assert.DoesNotContain("phase:", on.Output, StringComparison.Ordinal);
        Assert.Equal(Comparable(off.LoadSarif()), Comparable(on.LoadSarif()));
    }

    private GateRun PhaseRun(string timings)
    {
        return _repo.CheckTarget(
            _repo.FullPath("src/Lib.SmallTests/Lib.SmallTests.csproj"),
            new Dictionary<string, string>(StringComparer.Ordinal) { [PhaseTiming.SwitchVariable] = timings },
            "--affected",
            "--base",
            "origin/master");
    }

    // The SARIF with what differs between any two runs, switch or not, left out: the build's own wall time
    // (sy11a.buildSeconds) and the time stamp coverlet puts in a coverage file's name.
    private static string Comparable(JsonNode sarif)
    {
        JsonObject properties = sarif["runs"]![0]!["invocations"]![0]!["properties"]!.AsObject();
        Assert.True(properties.Remove("sy11a.buildSeconds"), "the SARIF has no sy11a.buildSeconds");
        return CoverageStamp.Replace(sarif.ToJsonString(), "coverage.cobertura.STAMP.xml");
    }

    [GeneratedRegex(@"coverage\.cobertura\.[0-9]+\.xml", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CoverageStamp { get; }

}
