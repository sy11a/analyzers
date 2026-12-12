using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <c>DebtReEvaluator</c> draws the repository boundary of the depth of inheritance in the same place as <c>debt</c> (#816):
/// with a repository root a base chain from a reference outside the repository counts once, without a root every base is walked.
/// </summary>
public sealed class DebtReEvaluatorBoundaryTests
{
    private const string Repository = "/work";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static bool ReEvaluates(InMemorySolution solution, string? repositoryRoot)
    {
        (Dictionary<string, LoadedProject> projects, Dictionary<string, LoadedSolution> solutions) = DebtHarness.Maps(solution);
        DebtReport report = new([], [], [], [], [], [], []);
        return DebtReEvaluator.ReEvaluate(projects, solutions, [], report, repositoryRoot, Token);
    }

    [Fact]
    public async Task ReEvaluate_WithoutARepositoryRoot_WalksTheWholeChainAndFindsTheDepthAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(DebtDepthBoundaryTests.OutsideChain(), Token);

        Assert.False(ReEvaluates(solution, repositoryRoot: null));
    }

    [Fact]
    public async Task ReEvaluate_WithTheRepositoryRoot_StopsAtTheBaseFromOutsideAndFindsNoDepthAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(DebtDepthBoundaryTests.OutsideChain(), Token);

        Assert.True(ReEvaluates(solution, Repository));
    }
}
