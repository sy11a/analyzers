using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class VacuityStepWiringTests
{
    private const string Repo = "/repo";
    private const string Source = "namespace Ns; public class C { [Xunit.Fact] public void M() { } }";

    private static readonly string[] _projects =
    [
        "/repo/src/Lib/Lib.csproj",
        "/repo/tests/Lib.Tests/Lib.Tests.csproj",
        "/repo/tests/Lib.Tests.Other/Lib.Tests.Other.csproj",
        "/repo/tests/Sy11a.Lint.TestSupport/Sy11a.Lint.TestSupport.csproj",
        "/repo/tests/Sy11a.Lint.EndToEndTests.Support/Sy11a.Lint.EndToEndTests.Support.csproj",
    ];

    private static ProjectGraph Graph() =>
        new(_projects.ToDictionary(static p => p, static _ => (IReadOnlyList<string>)[], StringComparer.Ordinal));

    private static BaseTreeOverlayPlan Plan(params string[] changed)
    {
        return VacuityStep.OverlayPlanFor(
            new ChangeSet("origin/master", "0123456789abcdef0123456789abcdef01234567", changed),
            Graph(),
            Repo,
            new HashSet<string>(["/repo/src/Lib/Lib.csproj"], StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("tests/Sy11a.Lint.TestSupport/Helper.cs")]
    [InlineData("tests/Sy11a.Lint.EndToEndTests.Support/Fixture.cs")]
    [InlineData("tests/Lib.Tests.Other/NotRunning.cs")]
    [InlineData("tests/Lib.Tests/Running.cs")]
    public void ASupportOrTestProjectChange_IsLaidOverFromTheHead(string path)
    {
        BaseTreeOverlayPlan plan = Plan(path);

        Assert.Equal([path], plan.HeadPaths);
        Assert.Empty(plan.Refused);
    }

    [Fact]
    public void AProductionProjectChange_StaysAtItsBaseVersion()
    {
        BaseTreeOverlayPlan plan = Plan("src/Lib/Calculator.cs", "tests/Sy11a.Lint.TestSupport/Helper.cs");

        Assert.Equal(["tests/Sy11a.Lint.TestSupport/Helper.cs"], plan.HeadPaths);
    }

    private static string? ProjectOf(string path) => path[..path.LastIndexOf('/', StringComparison.Ordinal)];

    [Fact]
    public void AGraphProjectWithoutFacts_IsUnknownAndNamed()
    {
        ChangeSet changes = new("origin/master", "0123456789abcdef0123456789abcdef01234567", ["src/Lib/Calculator.cs", "tests/Lib.Tests/Running.cs"]);
        HashSet<string> withFacts = new(_projects.Where(static p => !p.EndsWith("/src/Lib/Lib.csproj", StringComparison.Ordinal)), StringComparer.Ordinal);

        Assert.Equal("/repo/src/Lib/Lib.csproj", VacuityStep.UnknownProjectOwning(changes, Graph(), Repo, withFacts));
        Assert.Null(VacuityStep.UnknownProjectOwning(changes, Graph(), Repo, new HashSet<string>(_projects, StringComparer.Ordinal)));
    }

    [Fact]
    public void AFactlessProjectSharingADirectoryWithATestProject_IsUnknownWhicheverIsListedLast()
    {
        ChangeSet changes = new("origin/master", "0123456789abcdef0123456789abcdef01234567", ["tests/Shared/Row.cs"]);
        string[] shared = ["/repo/tests/Shared/A.csproj", "/repo/tests/Shared/B.csproj"];

        foreach (string[] order in new[] { shared, [shared[1], shared[0]] })
        {
            ProjectGraph graph = new(order.ToDictionary(static p => p, static _ => (IReadOnlyList<string>)[], StringComparer.Ordinal));
            HashSet<string> withFacts = new([shared[0]], StringComparer.Ordinal);

            Assert.Equal(shared[1], VacuityStep.UnknownProjectOwning(changes, graph, Repo, withFacts));
        }
    }

    private static AffectedRunInputs RunInputs(IReadOnlySet<string>? projectsWithFacts)
        => NoChangeInputs.RunInputs("/repo/src/Lib/Lib.csproj") with { ProjectsWithFacts = projectsWithFacts };

    private static VacuityInputs VacuityFor(params string[] changed) =>
        new(Repo, "dotnet", "/tmp", new ChangeSet("origin/master", "0123456789abcdef0123456789abcdef01234567", changed), Graph(), TimeSpan.FromMinutes(1));

    [Fact]
    public void WithoutKnownFacts_TheOverlayRefusesAndNamesTheProject_AndLaysNothingOver()
    {
        bool overlaid = false;

        string? refusal = VacuityStep.OverlayRefusal(_ => { overlaid = true; return null; }, VacuityFor("tests/Lib.Tests/Running.cs"), RunInputs(projectsWithFacts: null));

        Assert.False(overlaid);
        Assert.NotNull(refusal);
        Assert.Contains("/repo/tests/Lib.Tests/Lib.Tests.csproj", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void WithEveryProjectKnown_TheOverlayRunsOnThePlan()
    {
        IReadOnlyList<string>? laid = null;

        string? refusal = VacuityStep.OverlayRefusal(
            paths => { laid = paths; return null; },
            VacuityFor("tests/Lib.Tests/Running.cs"),
            RunInputs(new HashSet<string>(_projects, StringComparer.Ordinal)));

        Assert.Null(refusal);
        Assert.Equal(["tests/Lib.Tests/Running.cs"], laid);
    }

    [Fact]
    public void ADirectoryOutsideEveryGraphProject_IsNotUnknown()
    {
        ChangeSet changes = new("origin/master", "0123456789abcdef0123456789abcdef01234567", ["docs/readme.md"]);

        Assert.Null(VacuityStep.UnknownProjectOwning(changes, Graph(), Repo, new HashSet<string>(StringComparer.Ordinal)));
    }

    [Fact]
    public void SkippedProjects_NameTheTouchedProjectsThatDidNotRun()
    {
        Dictionary<string, TestMethodIndex> head = new(StringComparer.Ordinal)
        {
            ["tests/A.Tests/X.cs"] = TestMethodIndex.Parse(Source, CancellationToken.None),
            ["tests/B.Tests/X.cs"] = TestMethodIndex.Parse(Source, CancellationToken.None),
            ["tests/C.Tests/X.cs"] = TestMethodIndex.Parse(Source, CancellationToken.None),
        };
        HashSet<string> touched = new(head["tests/A.Tests/X.cs"].Methods.Keys, StringComparer.Ordinal);

        IReadOnlyList<string> skipped = VacuityStep.SkippedProjects(touched, head, path => ProjectOf(path), ["tests/B.Tests"]);

        Assert.Equal(["tests/A.Tests", "tests/C.Tests"], skipped);
    }

    [Fact]
    public void SkippedProjects_AreEmptyWhenEveryTouchedProjectRan_OrNoKeyIsTouched()
    {
        Dictionary<string, TestMethodIndex> head = new(StringComparer.Ordinal)
        {
            ["tests/A.Tests/X.cs"] = TestMethodIndex.Parse(Source, CancellationToken.None),
        };
        HashSet<string> touched = new(head["tests/A.Tests/X.cs"].Methods.Keys, StringComparer.Ordinal);

        Assert.Empty(VacuityStep.SkippedProjects(touched, head, path => ProjectOf(path), ["tests/A.Tests"]));
        Assert.Empty(VacuityStep.SkippedProjects(new HashSet<string>(StringComparer.Ordinal), head, path => ProjectOf(path), []));
    }
}
