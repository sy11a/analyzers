using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class AffectedRunInputsBuilderTests : IDisposable
{
    private const string Lib = "/w/Lib/Lib.csproj";
    private const string Other = "/w/Other/Other.csproj";
    private const string Small = "/w/Lib.Small/Lib.Small.csproj";
    private const string Medium = "/w/Lib.Medium/Lib.Medium.csproj";
    private const string Support = "/w/Support/Support.csproj";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Facts(string project, string isTestProject, string tier, string isTestingPlatformApplication = "")
        => string.Join('\n', $"project={project}", $"isTestProject={isTestProject}", $"isTestingPlatformApplication={isTestingPlatformApplication}", $"tier={tier}");

    private static string[] Sorted(params string[] paths) => [.. paths.Order(StringComparer.Ordinal)];

    private static ProjectGraph Graph()
    {
        Dictionary<string, IReadOnlyList<string>> edges = new(StringComparer.Ordinal)
        {
            [Lib] = [],
            [Other] = [],
            [Small] = [Lib, Support],
            [Medium] = [Lib],
            [Support] = [],
        };
        return new ProjectGraph(edges);
    }

    private static TestChangeAnalysis NoChanges()
    {
        ChangedLines lines = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal), NoRepositoryRoot.Value);
        return new TestChangeAnalysis([], new HashSet<string>(StringComparer.Ordinal), lines, []);
    }

    private AffectedRunInputs Build(IReadOnlyList<string>? perProjectBuildTargets)
    {
        _ = _temp.WriteFile("graph/lib.test.txt", Facts(Lib, string.Empty, string.Empty));
        _ = _temp.WriteFile("graph/other.test.txt", Facts(Other, string.Empty, string.Empty));
        _ = _temp.WriteFile("graph/small.test.txt", Facts(Small, "true", "small"));
        _ = _temp.WriteFile("graph/medium.test.txt", Facts(Medium, "true", "medium"));
        _ = _temp.WriteFile("graph/support.test.txt", Facts(Support, string.Empty, "small"));
        return AffectedRunInputsBuilder.Build(NoChanges(), [], Graph(), perProjectBuildTargets, _temp.Path);
    }

    [Fact]
    public void FullMode_BuildsEveryGraphProject_AndSplitsProductionFromSmallTested()
    {
        AffectedRunInputs inputs = Build(perProjectBuildTargets: null);

        Assert.Equal(Sorted(Lib, Other, Small, Medium, Support), inputs.BuiltProjects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(Sorted(Lib, Other), inputs.ProductionProjects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(Sorted(Lib, Small, Support), inputs.SmallTestedProjects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void ProjectsWithFacts_IsEveryFactProjectPath()
    {
        AffectedRunInputs inputs = Build(perProjectBuildTargets: null);

        Assert.NotNull(inputs.ProjectsWithFacts);
        Assert.Equal(Sorted(Lib, Other, Small, Medium, Support), inputs.ProjectsWithFacts.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    private AffectedRunInputs BuildMtpOnly(string tier)
    {
        _ = _temp.WriteFile("graph/lib.test.txt", Facts(Lib, string.Empty, string.Empty));
        _ = _temp.WriteFile("graph/small.test.txt", Facts(Small, string.Empty, tier, isTestingPlatformApplication: "true"));
        Dictionary<string, IReadOnlyList<string>> edges = new(StringComparer.Ordinal)
        {
            [Lib] = [],
            [Small] = [Lib],
        };
        return AffectedRunInputsBuilder.Build(NoChanges(), [], new ProjectGraph(edges), perProjectBuildTargets: null, _temp.Path);
    }

    [Fact]
    public void TestingPlatformOnlyProject_WithSmallTier_IsASmallTestProject_AndItsReferencesAreSmallTested()
    {
        AffectedRunInputs inputs = BuildMtpOnly("small");

        Assert.Equal(Sorted(Lib, Small), inputs.SmallTestedProjects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal([Lib], inputs.ProductionProjects, StringComparer.Ordinal);
    }

    [Fact]
    public void TestingPlatformOnlyProject_WithoutTier_IsNotAProductionProject()
    {
        AffectedRunInputs inputs = BuildMtpOnly(string.Empty);

        Assert.DoesNotContain(Small, inputs.ProductionProjects);
    }

    [Fact]
    public void ProjectsMode_BuildsTheClosureOfTheSelectedTestProjectsOnly()
    {
        AffectedRunInputs inputs = Build([Medium, Lib]);

        Assert.Equal(Sorted(Lib, Medium), inputs.BuiltProjects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.DoesNotContain(Other, inputs.BuiltProjects);
    }

    [Fact]
    public void ProjectsMode_BuiltProjectsIsTheReferenceClosureOfExactlyTheTargets()
    {
        AffectedRunInputs inputs = Build([Small]);

        Assert.Equal(Sorted(Lib, Small, Support), inputs.BuiltProjects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void ProjectsMode_ATestProjectThatIsNotATarget_AndItsOnlyReferences_AreNotBuilt()
    {
        AffectedRunInputs inputs = Build([Medium]);

        Assert.Equal(Sorted(Lib, Medium), inputs.BuiltProjects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.DoesNotContain(Small, inputs.BuiltProjects);
        Assert.DoesNotContain(Support, inputs.BuiltProjects);
    }

    [Fact]
    public void ProjectsMode_TargetsInAnotherSpellingOfTheSamePath_StillMatchTheGraph()
    {
        AffectedRunInputs inputs = Build(["/w/Other/../Medium/./../Lib.Medium/Lib.Medium.csproj"]);

        Assert.Equal(Sorted(Lib, Medium), inputs.BuiltProjects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }
}
