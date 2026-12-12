using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

/// <summary>
/// The test run directory of <c>sy11a-test check</c> is reset and bound into the sandbox only after a walk for links (#794): a link planted
/// at <c>artifacts</c>, <c>artifacts/sy11a-test</c> or <c>artifacts/sy11a-test/run</c> of the repository fails the reset with SYT-RUN, deletes and
/// creates nothing outside the tree, and no test process is started. The dotnet path is one that does not exist, so a process that was
/// started would show as a "could not start" problem.
/// </summary>
public sealed class TestRunLinkTests
{
    private const string MissingDotnet = "/nonexistent/sy11a-t27/dotnet";

    private static TestProject Project(string root)
    {
        Assert.True(TierLimits.TryGet("small", out TestTierLimit limit));
        string directory = Path.Combine(root, "tests", "Foo.Tests");
        return new TestProject("Foo.Tests", Path.Combine(directory, "Foo.Tests.csproj"), "tests/Foo.Tests/Foo.Tests.csproj", Path.Combine(directory, "bin", "Foo.Tests.dll"), limit);
    }

    // Every entry below the directory, relative and with its size, so that a deletion, a creation and a change all show.
    private static string[] Snapshot(string directory)
    {
        IEnumerable<string> entries = Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(directory, entry) + (File.Exists(entry) ? ":" + File.ReadAllText(entry) : "/"));
        return [.. entries.Order(StringComparer.Ordinal)];
    }

    [Theory]
    [InlineData("dir-link {R}/artifacts -> {O}")]
    [InlineData("mkdir {R}/artifacts; dir-link {R}/artifacts/sy11a-test -> {O}")]
    [InlineData("mkdir {R}/artifacts/sy11a-test; dir-link {R}/artifacts/sy11a-test/run -> {O}")]
    public async Task A_link_on_the_way_to_the_run_directory_fails_the_reset_and_touches_nothing_outsideAsync(string scenario)
    {
        // The victim sits where the recursive delete would reach it through the link, whichever segment is the link.
        using LinkLab lab = LinkLab.With(scenario + "; make {O}/run/victim.txt; make {O}/sy11a-test/run/victim.txt; make {O}/victim.txt");
        string outside = lab.Resolve("{O}");
        string[] before = Snapshot(outside);
        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        IReadOnlyList<ProjectRun> runs = await TestRunner.RunAsync(
            [Project(lab.Resolve("{R}"))], lab.Resolve("{R}"), MissingDotnet, touchedTestKeys: null, findings, problems, TestContext.Current.CancellationToken);

        Assert.Empty(runs);
        Assert.Empty(findings);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.StartsWith("could not reset artifacts/sy11a-test/run: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains("is a symbolic link", problem.Message, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(outside));
        Assert.True(File.Exists(Path.Combine(outside, "run", "victim.txt")));
        Assert.True(File.Exists(Path.Combine(outside, "sy11a-test", "run", "victim.txt")));
    }

    [Fact]
    public async Task A_link_planted_after_the_reset_stops_the_run_before_the_sandbox_bindAsync()
    {
        using LinkLab lab = LinkLab.With("mkdir {R}/artifacts/sy11a-test; dir-link {R}/artifacts/sy11a-test/run -> {O}; make {O}/victim.txt");
        string root = lab.Resolve("{R}");
        string outside = lab.Resolve("{O}");
        string[] before = Snapshot(outside);
        Assert.True(TierLimits.TryGet("small", out TestTierLimit limit));
        TestRunRequest request = new(
            MissingDotnet,
            Path.Combine(root, "tests", "Foo.Tests", "bin", "Foo.Tests.dll"),
            Path.Combine(root, "artifacts", "sy11a-test", "run", "001-Foo.Tests"),
            root,
            "Foo.Tests",
            limit,
            TrxFileName: "Foo.Tests.trx",
            FilterMethods: []);

        TestRunResult result = await TestProcessRunner.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(-1, result.ExitCode);
        Assert.False(result.HardKilled);
        Assert.StartsWith("could not bind the results directory of Foo.Tests into the sandbox: ", result.Output, StringComparison.Ordinal);
        Assert.Contains("is a symbolic link", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("could not start", result.Output, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(outside));
    }
}
