using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The selection rows of the analyzer-edge narrowing of `check --affected` (#1196, decision 0014 Part A): a test project
// that today's selection reaches ONLY through the analyzer references `Directory.Build.props` adds is dropped; a project
// with a real route stays; every unclear case keeps today's selection.
//
// The fixture is this repository's shape for a change to `Sy11a.Analyzers.TestGate`:
// - Sy11a.Gate and Sy11a.Lint are self-policy projects: they reach TestGate through the props analyzer reference;
// - Sy11a.Analyzers references TestGate itself (it packs it), so Sy11a.Lint, which references Sy11a.Analyzers, has a
//   real route too, and Sy11a.Lint.Tests is reached both ways;
// - Sy11a.Analyzers.Tests references TestGate itself as an assembly (a real edge, not in its analyzer-edge list);
// - Sy11a.Gate.Tests reaches TestGate through the props reference and Sy11a.Gate (itself reached only that way);
// - Sy11a.Docs.Tests reaches TestGate through the props reference only.
public sealed class AnalyzerEdgeSelectionTests
{
    private const string Root = "/repo";
    private const string TestGate = "Sy11a.Analyzers.TestGate";

    private static readonly string[] _todaysTestProjects =
    [
        "Sy11a.Analyzers.Tests",
        "Sy11a.Docs.Tests",
        "Sy11a.Gate.Tests",
        "Sy11a.Lint.Tests",
    ];

    private static string Src(string name) => $"{Root}/src/{name}/{name}.csproj";

    private static string Tests(string name) => $"{Root}/tests/{name}/{name}.csproj";

    private static ProjectGraph Graph()
    {
        return new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [Src(TestGate)] = [],
            [Src("Sy11a.Analyzers")] = [Src(TestGate)],
            [Src("Sy11a.Gate")] = [Src(TestGate)],
            [Src("Sy11a.Lint")] = [Src("Sy11a.Gate"), Src("Sy11a.Analyzers"), Src(TestGate)],
            [Tests("Sy11a.Analyzers.Tests")] = [Src(TestGate)],
            [Tests("Sy11a.Docs.Tests")] = [Src(TestGate)],
            [Tests("Sy11a.Gate.Tests")] = [Src("Sy11a.Gate"), Src(TestGate)],
            [Tests("Sy11a.Lint.Tests")] = [Src("Sy11a.Lint"), Src(TestGate)],
        });
    }

    // The `.anaedge.txt` evidence of the fixture: the props-declared analyzer references no project file names itself.
    private static Dictionary<string, IReadOnlySet<string>> Edges()
    {
        return new(StringComparer.Ordinal)
        {
            [Src(TestGate)] = Set(),
            [Src("Sy11a.Analyzers")] = Set(),
            [Src("Sy11a.Gate")] = Set(Src(TestGate)),
            [Src("Sy11a.Lint")] = Set(Src(TestGate)),
            [Tests("Sy11a.Analyzers.Tests")] = Set(),
            [Tests("Sy11a.Docs.Tests")] = Set(Src(TestGate)),
            [Tests("Sy11a.Gate.Tests")] = Set(Src(TestGate)),
            [Tests("Sy11a.Lint.Tests")] = Set(Src(TestGate)),
        };
    }

    private static HashSet<string> Set(params string[] paths) => new(paths, StringComparer.Ordinal);

    // Today's affected selection of a change to TestGate: the closure over every edge, TestGate itself as the change.
    private static AffectedSelection TodaysAffected()
    {
        List<SelectedProject> projects = [.. Graph().Projects
            .Order(StringComparer.Ordinal)
            .Select(path => new SelectedProject(
                Path.GetFileNameWithoutExtension(path),
                path,
                path == Src(TestGate) ? SelectionReason.Changed : SelectionReason.Dependent,
                path == Src(TestGate) ? null : TestGate)),];
        return new AffectedSelection(AffectedKind.Projects, projects, FullReason: null);
    }

    private static TestProjectFacts Facts(string name)
    {
        return new(
            ProjectPath: Tests(name),
            IsTestProject: "true",
            IsTestingPlatformApplication: string.Empty,
            Tier: "small",
            TargetPath: $"{Root}/tests/{name}/bin/{name}.dll",
            TargetFrameworks: string.Empty,
            LangVersion: string.Empty,
            TargetFramework: string.Empty);
    }

    private static AffectedTestSelection TodaysSelectionOf(params string[] names)
    {
        List<TestProject> all = TestProjectSelector.Select([.. names.Select(name => Facts(name))], allowedProjectPaths: null, Root, []);
        IReadOnlyList<RunProject> runProjects =
            [.. all.Select(project => new RunProject(project.Name, project.RepoRelativePath, "dependent", Via: TestGate))];
        return new AffectedTestSelection(all, runProjects, FullReason: null, [.. all.Select(project => project.ProjectPath)]);
    }

    private static AffectedTestSelection TodaysSelection() => TodaysSelectionOf(_todaysTestProjects);

    private static string[] Names(AffectedTestSelection selection)
    {
        string[] names = [.. selection.TestProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        string[] runNames = [.. selection.SelectedRunProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        Assert.Equal(names, runNames);
        return names;
    }

    private static AffectedTestSelection NarrowTodays(Dictionary<string, IReadOnlySet<string>> edges)
        => AnalyzerEdgeSelection.Narrow(TodaysSelection(), TodaysAffected(), Graph(), edges);

    // An analyzer-only change drops the projects reached only through the props analyzer reference and keeps the ones
    // with a real route.
    [Fact]
    public void AnalyzerChange_DropsTheProjectsReachedOnlyThroughTheAnalyzerEdge()
    {
        AffectedTestSelection narrowed = NarrowTodays(Edges());

        Assert.Equal(["Sy11a.Analyzers.Tests", "Sy11a.Lint.Tests"], Names(narrowed));
    }

    // A project file's own reference to the analyzer project is a real edge: its project stays.
    [Fact]
    public void AnalyzerChange_ARealReferenceKeepsItsProject()
    {
        AffectedTestSelection narrowed = NarrowTodays(Edges());

        Assert.Contains(narrowed.TestProjects, project => project.Name is "Sy11a.Analyzers.Tests");
    }

    // Sy11a.Lint.Tests reaches TestGate through the props reference AND through Sy11a.Lint -> Sy11a.Analyzers: the
    // real route keeps it.
    [Fact]
    public void AnalyzerChange_AProjectReachedBothWaysStays()
    {
        AffectedTestSelection narrowed = NarrowTodays(Edges());

        Assert.Contains(narrowed.TestProjects, project => project.Name is "Sy11a.Lint.Tests");
        Assert.Contains(Src(TestGate), Edges()[Tests("Sy11a.Lint.Tests")]);
    }

    // The report names each dropped project and the analyzer project it was reached through, one line each, after a
    // blank line; a project reached through another dropped project (Gate.Tests through Sy11a.Gate) names the
    // analyzer project too.
    [Fact]
    public void AnalyzerChange_TheReportNamesEachDroppedProject()
    {
        AffectedTestSelection narrowed = NarrowTodays(Edges());

        Assert.Equal(
            Environment.NewLine
                + "analyzer-edge only: Sy11a.Docs.Tests (reached only through Directory.Build.props analyzer reference Sy11a.Analyzers.TestGate)"
                + Environment.NewLine
                + "analyzer-edge only: Sy11a.Gate.Tests (reached only through Directory.Build.props analyzer reference Sy11a.Analyzers.TestGate)"
                + Environment.NewLine,
            narrowed.PolicyOnlyNote);
    }

    [Fact]
    public void ReportLine_NamesTheProjectAndTheAnalyzerProject()
    {
        Assert.Equal(
            "analyzer-edge only: A.Tests (reached only through Directory.Build.props analyzer reference Analyzer)",
            AnalyzerEdgeSelection.ReportLine("A.Tests", "Analyzer"));
    }

    // The policy-only line of #1126 stays in front of the analyzer-edge lines when both narrowings apply.
    [Fact]
    public void AnalyzerChange_ThePolicyOnlyLineStaysInFront()
    {
        AffectedTestSelection today = TodaysSelection() with { PolicyOnlyNote = "policy line" };

        AffectedTestSelection narrowed = AnalyzerEdgeSelection.Narrow(today, TodaysAffected(), Graph(), Edges());

        Assert.NotNull(narrowed.PolicyOnlyNote);
        Assert.StartsWith("policy line" + Environment.NewLine + "analyzer-edge only: ", narrowed.PolicyOnlyNote, StringComparison.Ordinal);
    }

    // The build stays today's: the build is the check for the dropped projects.
    [Fact]
    public void AnalyzerChange_KeepsTodaysBuildTargetsAndFullReason()
    {
        AffectedTestSelection today = TodaysSelection();

        AffectedTestSelection narrowed = NarrowTodays(Edges());

        Assert.NotNull(narrowed.PerProjectBuildTargets);
        Assert.Equal(today.PerProjectBuildTargets, narrowed.PerProjectBuildTargets);
        Assert.Equal(4, narrowed.PerProjectBuildTargets.Count);
        Assert.Null(narrowed.FullReason);
    }

    // It never adds a project: a project today's selection did not hold stays out, even when a real route reaches it.
    [Fact]
    public void AnalyzerChange_NeverAddsAProject()
    {
        AffectedTestSelection today = TodaysSelectionOf("Sy11a.Docs.Tests", "Sy11a.Lint.Tests");

        AffectedTestSelection narrowed = AnalyzerEdgeSelection.Narrow(today, TodaysAffected(), Graph(), Edges());

        Assert.Equal(["Sy11a.Lint.Tests"], Names(narrowed));
    }

    // Unclear evidence keeps today's selection: a project the walk meets without its `.anaedge.txt`.
    [Fact]
    public void MissingEvidenceForAProject_KeepsTodaysSelection()
    {
        AffectedTestSelection today = TodaysSelection();
        Dictionary<string, IReadOnlySet<string>> edges = Edges();
        _ = edges.Remove(Tests("Sy11a.Docs.Tests"));

        Assert.Same(today, AnalyzerEdgeSelection.Narrow(today, TodaysAffected(), Graph(), edges));
    }

    // No evidence at all (an older targets file wrote no `.anaedge.txt`): today's selection.
    [Fact]
    public void NoEvidence_KeepsTodaysSelection()
    {
        AffectedTestSelection today = TodaysSelection();

        Assert.Same(today, AnalyzerEdgeSelection.Narrow(today, TodaysAffected(), Graph(), new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)));
    }

    // A narrowing that would leave no project keeps today's selection.
    [Fact]
    public void ANarrowingThatLeavesNoProject_KeepsTodaysSelection()
    {
        AffectedTestSelection today = TodaysSelectionOf("Sy11a.Docs.Tests", "Sy11a.Gate.Tests");

        AffectedTestSelection narrowed = AnalyzerEdgeSelection.Narrow(today, TodaysAffected(), Graph(), Edges());

        Assert.Same(today, narrowed);
        Assert.Null(narrowed.PolicyOnlyNote);
    }

    // A change to a project with only real dependents drops nothing: today's selection, no report line.
    [Fact]
    public void AChangeWithOnlyRealRoutes_KeepsTodaysSelection()
    {
        AffectedTestSelection today = TodaysSelectionOf("Sy11a.Gate.Tests", "Sy11a.Lint.Tests");
        AffectedSelection affected = new(
            AffectedKind.Projects,
            [
                new SelectedProject("Sy11a.Gate", Src("Sy11a.Gate"), SelectionReason.Changed, Via: null),
                new SelectedProject("Sy11a.Gate.Tests", Tests("Sy11a.Gate.Tests"), SelectionReason.Dependent, "Sy11a.Gate"),
                new SelectedProject("Sy11a.Lint", Src("Sy11a.Lint"), SelectionReason.Dependent, "Sy11a.Gate"),
                new SelectedProject("Sy11a.Lint.Tests", Tests("Sy11a.Lint.Tests"), SelectionReason.Dependent, "Sy11a.Lint"),
            ],
            FullReason: null);

        AffectedTestSelection narrowed = AnalyzerEdgeSelection.Narrow(today, affected, Graph(), Edges());

        Assert.Same(today, narrowed);
    }

    // The changed projects of the selection do not give the selection back over the graph (a changed project the graph
    // does not hold, so its dependents look unreached): the narrowing cannot tell how a project was reached.
    [Fact]
    public void ASelectionTheGraphDoesNotReproduce_KeepsTodaysSelection()
    {
        AffectedTestSelection today = TodaysSelection();
        AffectedSelection affected = TodaysAffected() with
        {
            Projects = [.. TodaysAffected().Projects, new SelectedProject("Stray.Tests", Tests("Stray.Tests"), SelectionReason.Dependent, TestGate)],
        };

        Assert.Same(today, AnalyzerEdgeSelection.Narrow(today, affected, Graph(), Edges()));
    }

    // No changed project in the selection: nothing to walk from.
    [Fact]
    public void ASelectionWithoutAChangedProject_KeepsTodaysSelection()
    {
        AffectedTestSelection today = TodaysSelection();
        AffectedSelection affected = TodaysAffected() with
        {
            Projects = [.. TodaysAffected().Projects.Select(project => project with { Reason = SelectionReason.Dependent })],
        };

        Assert.Same(today, AnalyzerEdgeSelection.Narrow(today, affected, Graph(), Edges()));
    }

    // A full selection is not narrowed.
    [Fact]
    public void AFullSelection_KeepsTodaysSelection()
    {
        AffectedTestSelection today = TodaysSelection();
        AffectedSelection full = new(AffectedKind.Full, [], "Directory.Build.props");

        Assert.Same(today, AnalyzerEdgeSelection.Narrow(today, full, Graph(), Edges()));
    }

    // A caller without a graph or a graph run dir (mutate) keeps today's selection.
    [Fact]
    public void Apply_WithoutGraphOrRunDirectory_KeepsTodaysSelection()
    {
        AffectedTestSelection today = TodaysSelection();

        Assert.Same(today, AnalyzerEdgeSelection.Apply(today, TodaysAffected(), graph: null, graphDirectory: "/nowhere"));
        Assert.Same(today, AnalyzerEdgeSelection.Apply(today, TodaysAffected(), Graph(), graphDirectory: null));
    }

    // The run dir has no `.anaedge.txt` at all: today's selection.
    [Fact]
    public void Apply_RunDirectoryWithoutEvidence_KeepsTodaysSelection()
    {
        using TempDirectory temp = new();
        AffectedTestSelection today = TodaysSelection();

        Assert.Same(today, AnalyzerEdgeSelection.Apply(today, TodaysAffected(), Graph(), temp.Path));
    }

    // An unreadable evidence file (here: empty, MSBuild always writes line 1) makes the evidence unclear.
    [Fact]
    public void Apply_UnclearEvidenceFile_KeepsTodaysSelection()
    {
        using TempDirectory temp = new();
        WriteEvidence(temp, Edges());
        _ = temp.WriteFile("broken.anaedge.txt", string.Empty);
        AffectedTestSelection today = TodaysSelection();

        Assert.Same(today, AnalyzerEdgeSelection.Apply(today, TodaysAffected(), Graph(), temp.Path));
    }

    // The production entry point reads the run dir's evidence and narrows.
    [Fact]
    public void Apply_ReadsTheRunDirectoryEvidenceAndNarrows()
    {
        using TempDirectory temp = new();
        WriteEvidence(temp, Edges());

        AffectedTestSelection narrowed = AnalyzerEdgeSelection.Apply(TodaysSelection(), TodaysAffected(), Graph(), temp.Path);

        Assert.Equal(["Sy11a.Analyzers.Tests", "Sy11a.Lint.Tests"], Names(narrowed));
    }

    private static void WriteEvidence(TempDirectory temp, Dictionary<string, IReadOnlySet<string>> edges)
    {
        int index = 0;
        foreach ((string project, IReadOnlySet<string> references) in edges)
        {
            _ = temp.WriteFile(index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".anaedge.txt", string.Concat(references.Prepend(project).Select(line => line + "\n")));
            index++;
        }
    }
}
