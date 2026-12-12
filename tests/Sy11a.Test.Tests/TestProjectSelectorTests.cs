using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class TestProjectSelectorTests
{
    private const string Root = "/repo";

    private const long Megabyte = 1024L * 1024;

    private readonly List<ToolProblem> _problems = [];

    private static TestProjectFacts Facts(
        string name,
        string isTest = "true",
        string? isMtp = null,
        string tier = "small",
        string? targetFrameworks = null)
    {
        return new(
            ProjectPath: $"/repo/src/{name}/{name}.csproj",
            IsTestProject: isTest,
            IsTestingPlatformApplication: isMtp ?? string.Empty,
            Tier: tier,
            TargetPath: $"/repo/src/{name}/bin/{name}.dll",
            TargetFrameworks: targetFrameworks ?? string.Empty,
            LangVersion: string.Empty,
            TargetFramework: string.Empty);
    }

    private List<TestProject> Select(params TestProjectFacts[] facts)
        => TestProjectSelector.Select(facts, allowedProjectPaths: null, Root, _problems);

    [Theory]
    [InlineData("true", "")]
    [InlineData("TRUE", "")]
    [InlineData("", "true")]
    [InlineData("false", "True")]
    public void Select_PicksProjectsWithEitherTestFlag(string isTest, string isMtp)
    {
        List<TestProject> selected = Select(Facts("A.Tests", isTest, isMtp));

        TestProject project = Assert.Single(selected);
        Assert.Equal("A.Tests", project.Name);
        Assert.Equal("src/A.Tests/A.Tests.csproj", project.RepoRelativePath);
        Assert.Equal("small", project.Tier.Tier);
        Assert.Empty(_problems);
    }

    // #1284: the project's Sy11aTestMemoryMb is its memory threshold; absent, invalid, zero or negative is 6 GB and
    // records no given value. Minor 6: the given value is kept, so a clamped threshold can be named.
    [Theory]
    [InlineData("2048", 2048L * 1024 * 1024, 2048L)]
    [InlineData("1024", 1024L * 1024 * 1024, 1024L)]
    [InlineData("", TestMemoryGuard.DefaultThresholdBytes, null)]
    [InlineData("abc", TestMemoryGuard.DefaultThresholdBytes, null)]
    [InlineData("0", TestMemoryGuard.DefaultThresholdBytes, null)]
    [InlineData("-2048", TestMemoryGuard.DefaultThresholdBytes, null)]
    public void Select_TakesTheProjectsMemoryThreshold(string memoryMb, long expected, long? given)
    {
        TestProject project = Assert.Single(Select(Facts("A.Tests") with { MemoryMb = memoryMb }));

        Assert.Equal((expected, given), (project.MemoryThresholdBytes, project.MemoryThresholdGivenMegabytes));
        Assert.Empty(_problems);
    }

    // Minor 6: a value below 512 MiB is raised to the floor; the given value stays on the project.
    [Theory]
    [InlineData("1", 1L)]
    [InlineData("100", 100L)]
    [InlineData("511", 511L)]
    public void Select_RaisesAThresholdBelowTheFloorTo512Megabytes(string memoryMb, long given)
    {
        TestProject project = Assert.Single(Select(Facts("A.Tests") with { MemoryMb = memoryMb }));

        Assert.Equal(512 * Megabyte, project.MemoryThresholdBytes);
        Assert.Equal(given, project.MemoryThresholdGivenMegabytes);
    }

    // Minor 6: a value above the machine's total memory is lowered to it (whole megabytes); a machine that does not
    // say its total memory keeps the value.
    [Fact]
    public void Select_LowersAThresholdAboveTheTotalMemoryToIt()
    {
        TestProject project = Assert.Single(Select(Facts("A.Tests") with { MemoryMb = "99999999" }));

        long expected = TestMemoryGuard.ReadTotalBytes() is { } total ? total / Megabyte * Megabyte : 99999999L * Megabyte;
        Assert.Equal(expected, project.MemoryThresholdBytes);
        Assert.Equal(99999999L, project.MemoryThresholdGivenMegabytes);
    }

    // Ruling 3 (#1282): the targets record IsTestProject untrimmed, and the selector compares it as MSBuild does, so a
    // padded ' true ' is no test project.
    [Theory]
    [InlineData(" true ", "")]
    [InlineData("true ", "")]
    [InlineData("", " true")]
    public void Select_APaddedTestFlag_IsNoTestProject(string isTest, string isMtp)
    {
        Assert.Empty(Select(Facts("A.Tests", isTest, isMtp)));
        Assert.Empty(_problems);
    }

    [Fact]
    public void Select_NeverSelectsTestSupport()
    {
        List<TestProject> selected = Select(Facts("Support", isTest: string.Empty, tier: "small"));

        Assert.Empty(selected);
        Assert.Empty(_problems);
    }

    [Fact]
    public void Select_NonTestProjectRecordedTwice_NeverFails()
    {
        List<TestProject> selected = Select(
            Facts("Lib", isTest: string.Empty, targetFrameworks: "net8.0;net10.0"),
            Facts("Lib", isTest: string.Empty, targetFrameworks: "net8.0;net10.0"));

        Assert.Empty(selected);
        Assert.Empty(_problems);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Small")]
    [InlineData("tiny")]
    public void Select_ReportsProjectProblem_ForInvalidTier(string tier)
    {
        List<TestProject> selected = Select(Facts("A.Tests", tier: tier));

        Assert.Empty(selected);
        ToolProblem problem = Assert.Single(_problems);
        Assert.Equal("SYT-PROJECT", problem.Id);
        Assert.Contains("A.Tests", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("net10.0")]
    [InlineData("net8.0;net10.0")]
    public void Select_ReportsProjectProblem_ForTargetFrameworks(string frameworks)
    {
        List<TestProject> selected = Select(Facts("A.Tests", targetFrameworks: frameworks));

        Assert.Empty(selected);
        ToolProblem problem = Assert.Single(_problems);
        Assert.Equal("SYT-PROJECT", problem.Id);
        Assert.Contains("TargetFrameworks", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Select_ReportsProjectProblem_ForDuplicateTestProjectRecords()
    {
        List<TestProject> selected = Select(Facts("A.Tests"), Facts("A.Tests"));

        Assert.Empty(selected);
        ToolProblem problem = Assert.Single(_problems);
        Assert.Equal("SYT-PROJECT", problem.Id);
        Assert.Contains("A.Tests", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Select_RestrictsToAllowedProjectPaths()
    {
        List<TestProject> selected = TestProjectSelector.Select(
            [Facts("A.Tests"), Facts("B.Tests", tier: "tiny")],
            [with(StringComparer.Ordinal), "/repo/src/A.Tests/A.Tests.csproj"],
            Root,
            _problems);

        Assert.Equal("A.Tests", Assert.Single(selected).Name);
        Assert.Empty(_problems);
    }
}
