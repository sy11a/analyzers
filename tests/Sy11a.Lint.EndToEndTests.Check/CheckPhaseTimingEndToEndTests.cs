using System.Text.Json.Nodes;
using Sy11a.Gate;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// #1368 C8 end to end: `sy11a-lint check --full` with SY11A_PHASE_TIMINGS=1 writes its phase lines to stderr and the SARIF a
/// run with the switch off writes; a default run's stderr has no phase line.
/// </summary>
public sealed class CheckPhaseTimingEndToEndTests : IDisposable
{
    private static readonly string[] _fullPhases = ["probes", "sandbox", "restore", "trust", "build", "verify", "analysis"];

    private readonly CheckRepo _repo;

    public CheckPhaseTimingEndToEndTests(PackedPolicy policy) => _repo = new CheckRepo(policy);

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task CleanLibrary_WithTheSwitch_WritesThePhaseLinesAndTheSameSarifAsync()
    {
        _repo.CopyFixture("Clean", "Clean");

        ToolRun on = await _repo.CheckCopiedAsync("Clean", RunEnvironment("1"));
        string onSarif = Comparable(on.Sarif);
        ToolRun off = await _repo.CheckCopiedAsync("Clean", RunEnvironment(string.Empty));

        on.AssertExit(0);
        off.AssertExit(0);
        PhaseLines.AssertOnlyWithTheSwitch(on.Stderr, off.Stderr, _fullPhases);
        Assert.DoesNotContain("phase:", on.Stdout, StringComparison.Ordinal);
        Assert.Equal(Comparable(off.Sarif), onSarif);
    }

    private IReadOnlyDictionary<string, string> RunEnvironment(string timings)
        => new Dictionary<string, string>(_repo.Policy.Environment, StringComparer.Ordinal) { [PhaseTiming.SwitchVariable] = timings };

    // The SARIF with what differs between any two runs, switch or not, left out: the build's own wall time
    // (sy11a.buildSeconds) and the per-project logs of the run's private build directory (sy11a.sourceLogs,
    // <run>/build/<guid>.sarif).
    private static string Comparable(JsonNode sarif)
    {
        JsonNode copy = sarif.DeepClone();
        JsonObject properties = Invocation(copy)["properties"]!.AsObject();
        Assert.True(properties.Remove("sy11a.buildSeconds"), "the SARIF has no sy11a.buildSeconds");
        Assert.True(properties.Remove("sy11a.sourceLogs"), "the SARIF has no sy11a.sourceLogs");
        return copy.ToJsonString();
    }
}
