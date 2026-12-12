using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The debt draft draws the repository boundary where the analyzer does, and walks every base when it does not know the
/// repository root.
/// </summary>
public sealed class MetricDebtBuilderBoundaryTests
{
    private const string Leaf = "T:App.Leaf";

    [Theory]
    [InlineData(null, 5)]
    [InlineData("/work", null)]
    public async Task Collect_ForABaseChainFromOutsideTheRepository_WalksItOnlyWhenTheRepositoryRootIsUnknownAsync(string? repositoryRoot, int? expectedDepth)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using InMemorySolution solution = await InMemorySolution.CreateAsync(DebtDepthBoundaryTests.OutsideChain(), token);

        IReadOnlyList<MetricDebtDraftEntry> entries = MetricDebtBuilder.Collect(solution.Loaded, repositoryRoot, token);

        Assert.Equal(expectedDepth, entries.SingleOrDefault(entry => string.Equals(entry.Symbol, Leaf, StringComparison.Ordinal))?.DepthOfInheritance);
    }
}
