using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class TestRetryPlannerTests
{
    private const string Results = "/work/repo/results/Foo.Tests";

    private static TestRunRequest CreateRequest(string tier)
    {
        Assert.True(TierLimits.TryGet(tier, out TestTierLimit limit));
        return new TestRunRequest(
            "/usr/share/dotnet/dotnet",
            "/work/repo/src/Foo.Tests/bin/Foo.Tests.dll",
            Results,
            "/work/repo",
            "Foo.Tests",
            limit,
            "Foo.Tests.trx",
            []);
    }

    private static TestRunResult Run(int exitCode, bool hardKilled = false)
        => new(ExitCode: exitCode, HardKilled: hardKilled, Output: string.Empty);

    private static TrxTestResult Result(string outcome, string? key)
        => new(TestName: key + "(x)", Outcome: outcome, Message: null, MethodKey: key);

    [Theory]
    [InlineData("medium")]
    [InlineData("large")]
    public void CreateRetry_PlansAFilteredRetry_ForMediumAndLargeFailures(string tier)
    {
        TestRunRequest first = CreateRequest(tier);

        TestRunRequest? retry = TestRetryPlanner.CreateRetry(
            first,
            Run(2),
            [Result("Failed", "N.B"), Result("Passed", "N.P"), Result("Failed", "N.A"), Result("Failed", "N.B")]);

        Assert.NotNull(retry);
        Assert.Equal(Path.Combine(Results, "retry"), retry.ResultsDirectory);
        Assert.Equal("Foo.Tests.retry.trx", retry.TrxFileName);
        Assert.Equal<IEnumerable<string>>(["N.B", "N.A"], retry.FilterMethods);
        Assert.Equal(first with { ResultsDirectory = retry.ResultsDirectory, TrxFileName = retry.TrxFileName, FilterMethods = retry.FilterMethods }, retry);
        Assert.Equal(first.DotnetPath, retry.DotnetPath);
        Assert.Equal(first.TargetPath, retry.TargetPath);
        Assert.Equal(first.RepositoryRoot, retry.RepositoryRoot);
        Assert.Equal(first.ProjectName, retry.ProjectName);
        Assert.Equal(first.Tier, retry.Tier);
    }

    [Fact]
    public void CreateRetry_ReturnsNull_ForSmallTier()
        => Assert.Null(TestRetryPlanner.CreateRetry(CreateRequest("small"), Run(2), [Result("Failed", "N.A")]));

    [Theory]
    [InlineData(0, false)]
    [InlineData(3, false)]
    [InlineData(8, false)]
    [InlineData(2, true)]
    public void CreateRetry_ReturnsNull_WhenTheFirstRunIsNotAPlainFailure(int exitCode, bool hardKilled)
        => Assert.Null(TestRetryPlanner.CreateRetry(CreateRequest("medium"), Run(exitCode, hardKilled), [Result("Failed", "N.A")]));

    [Fact]
    public void CreateRetry_ReturnsNull_ForANullTrx()
        => Assert.Null(TestRetryPlanner.CreateRetry(CreateRequest("medium"), Run(2), firstTrx: null));

    [Fact]
    public void CreateRetry_ReturnsNull_WithoutFailedResults()
    {
        Assert.Null(TestRetryPlanner.CreateRetry(
            CreateRequest("medium"), Run(2), [Result("Passed", "N.A"), Result("NotExecuted", "N.B")]));
    }

    [Fact]
    public void CreateRetry_ReturnsNull_WhenEveryFailedResultHasNoKey()
    {
        Assert.Null(TestRetryPlanner.CreateRetry(
            CreateRequest("medium"), Run(2), [Result("Failed", key: null), Result("Failed", key: null)]));
    }

    [Fact]
    public void CreateRetry_MatchesFailedCaseInsensitively_AndSkipsPassedAndNullKeys()
    {
        TestRunRequest? retry = TestRetryPlanner.CreateRetry(
            CreateRequest("large"),
            Run(2),
            [Result("failed", "N.A"), Result("Passed", "N.P"), Result("FAILED", key: null), Result("Failed", "N.B")]);

        Assert.NotNull(retry);
        Assert.Equal<IEnumerable<string>>(["N.A", "N.B"], retry.FilterMethods);
    }
}
