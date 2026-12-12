using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

/// <summary>
/// #1369 S4-1b: the one sandbox decision of a sy11a-test run (<see cref="TestSandboxDecision"/>) is lazy: the constructor does
/// no I/O, and a run that ends before its restore (an early exit, the empty change set of #1368 C3) disposes a decision that
/// never decided, which creates and deletes nothing. The memoized second <see cref="TestSandboxDecision.PrepareAsync"/> needs
/// the real probes, so its row is a process row (Sy11a.Test.ProcessTests TestRestoreSandboxTests). #1519: the gate's refusals
/// of the host packages root name sy11a-test's sandboxes by <see cref="TestSandboxDecision.Sandboxes"/>, where the arch keeps
/// its own words (the arch rows pin them byte-equal). Vacuity: on 3f0d7ebe1 <c>TestSandboxDecision</c> does not exist (the
/// class does not compile), and the host root's refusal named "the restore and load sandboxes" for every tool.
/// </summary>
public sealed class TestSandboxDecisionTests : IDisposable
{
    private readonly TempDirectory _repository = new();

    public void Dispose() => _repository.Dispose();

    // #1369 S4-1b: constructed and disposed without PrepareAsync, the decision holds no bwrap, no network programs and no
    // packages, and the repository it names is left as it was: nothing was probed, created or deleted. Vacuity: on 3f0d7ebe1
    // the type does not exist; a decision that probed in its constructor would hold a bwrap or packages here.
    [Fact]
    public void ADecisionDisposedBeforeItsFirstPrepare_HoldsNothingAndLeavesTheRepositoryAsItWas()
    {
        string marker = _repository.WriteFile("marker.txt", "kept");
        using TestSandboxDecision decision = new(_repository.Path);

        decision.Dispose();

        Assert.Equal(_repository.Path, decision.RepositoryRoot, StringComparer.Ordinal);
        Assert.Null(decision.BubblewrapPath);
        Assert.Null(decision.Network);
        Assert.Null(decision.Packages);
        Assert.Equal([marker], Directory.EnumerateFileSystemEntries(_repository.Path), StringComparer.Ordinal);
    }

    // #1369 S4-1b: a decision needs the checkout its probes resolve against. Vacuity: on 3f0d7ebe1 the type does not exist.
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void ADecisionWithoutARepositoryRoot_IsRefusedAtConstruction(string repositoryRoot)
        => _ = Assert.Throws<ArgumentException>(() => new TestSandboxDecision(repositoryRoot));

    // #1519: the host packages root that cannot be resolved, as sy11a-test's decision meets it (ToolPackages.ForRun with
    // TestSandboxDecision.Sandboxes, before any folder is created): the refusal names "the sandboxes of sy11a-test" in its tag
    // and in its consequence, and never the arch's "the restore and load sandboxes". Vacuity: on 3f0d7ebe1 the decision does not
    // exist, and ForRun had no `sandboxes` and always named the arch's sandboxes.
    [Fact]
    public void AnUnresolvedHostPackagesRoot_NamesTheSandboxesOfSy11aTest()
    {
        string message = Assert.Throws<BuildSandboxException>(() => ToolPackages.ForRun(hostRoot: null, "sy11a-test-packages-", TestSandboxDecision.Sandboxes)).Message;

        Assert.Equal(
            "the host packages root, which the sandboxes of sy11a-test read as NuGet's fallback folder, cannot be resolved: `dotnet nuget locals global-packages --list`, run outside the repository, named no folder (no dotnet host, a run that failed or timed out, or no global-packages line); the sandboxes of sy11a-test cannot keep the host's packages read-only (decision 0009, #1369, #1425)",
            message,
            StringComparer.Ordinal);
    }

    // #1369 S4-1b (the review's minor 2): a made decision that carries a refusal and the run's packages keeps no packages - the
    // run folder it came with is deleted as the decision is taken, so none outlives a refused run - and PrepareAsync answers
    // the refusal. Vacuity: on 53b149a64^ the refused decision kept its run folder until nothing deleted it.
    [Fact]
    public async Task ARefusedMadeDecision_DeletesTheRunFolderItCameWith_AndAnswersTheRefusalAsync()
    {
        string runFolder = Directory.CreateDirectory(Path.Combine(_repository.Path, "run-packages")).FullName;
        _ = _repository.WriteFile("run-packages/a.nupkg", "package");
        string hostRoot = Directory.CreateDirectory(Path.Combine(_repository.Path, "host-packages")).FullName;

        using TestSandboxDecision decision = new(_repository.Path, new ToolSandboxDecision(BubblewrapPath: null, Network: null, Refusal: "refused"), new ToolPackages(runFolder, hostRoot));

        Assert.False(Directory.Exists(runFolder), "the refused decision kept its run folder");
        Assert.True(Directory.Exists(hostRoot), "the refused decision deleted the host root");
        Assert.Null(decision.Packages);
        Assert.Equal("refused", await decision.PrepareAsync(TestContext.Current.CancellationToken), StringComparer.Ordinal);
    }
}
