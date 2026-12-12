using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

/// <summary>
/// #1369 S4-2b row 11: the project-graph read of a sy11a-test run runs in the build sandbox (TestGraphRead, under the run's
/// one decision), and a read the sandbox refuses is an <see cref="AffectedException"/> under SYT-PREFLIGHT, which the shared
/// retry (<see cref="CommonSteps.LoadGraphWithRetryAsync"/>) never retries: the plan is deterministic. The row's decision is
/// a refused one (TestSandboxDecision's seam), so nothing is probed or started. Vacuity: on 9033bcc4f LoadGraphWithRetryAsync
/// takes no sandbox decision (the class does not compile), and every graph failure was SY-GRAPH with one retry.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class TestGraphReadRefusalTests : IDisposable
{
    private const string DecisionRefusal = "the fixture's decision is refused";

    private readonly TempDirectory _repository = new();

    public void Dispose() => _repository.Dispose();

    // The refused decision: SYT-PREFLIGHT with the graph read's prefix and the decision's text, not a graph failure; no
    // "retrying after" line on stderr; the graph directory the retry would reset is left empty; and the bogus dotnet never ran
    // (a started read would have failed as SY-GRAPH and been retried).
    [Fact]
    public async Task AGraphReadTheBuildSandboxRefuses_IsSytPreflight_AndIsNotRetriedAsync()
    {
        using TestSandboxDecision sandbox = new(_repository.Path, new ToolSandboxDecision(BubblewrapPath: null, Network: null, DecisionRefusal), packages: null);
        string graphDirectory = _repository.Combine("temp", "graph");

        (AffectedException refused, string stderr) = await StderrCapture.RunAsync(
            async () => await Assert.ThrowsAsync<AffectedException>(async () => _ = await CommonSteps.LoadGraphWithRetryAsync(
                _repository.Combine("Fixture.slnx"), graphDirectory, _repository.Combine("sy11a-test.targets"), _repository.Path, sandbox,
                _repository.Combine("no-such-dotnet"), TestContext.Current.CancellationToken)));

        Assert.Equal("SYT-PREFLIGHT", refused.RuleId, StringComparer.Ordinal);
        Assert.False(refused.IsGraphFailure);
        Assert.Equal("the build sandbox cannot run the graph read: " + DecisionRefusal, refused.Message, StringComparer.Ordinal);
        Assert.DoesNotContain("retrying after", stderr, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(graphDirectory));
    }
}
