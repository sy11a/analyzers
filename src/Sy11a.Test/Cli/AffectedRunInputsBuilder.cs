using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The Cli-side bundle ExecuteSelectedAsync consumes in affected mode, and
// the report-only `check --full` section (#345) consumes the same shape in
// full mode. The affected-mode `Build` takes a `TestChangeAnalysis` from
// the diff; the full-mode `BuildForFull` builds one with `WholeFile:
// true` for every `.cs` file of every production project (the rule
// universe the affected run never sees, R-070). The remaining fields are
// the same: the solution's project directories (R-080), the small-tested
// projects (R-082, transitive ProjectReference closure from every small
// test project), the production projects (not a test project per the
// `IsTestProject` helper below, Tier empty after trimming — test support
// projects have a tier), and the projects this run actually built (every
// project in `graph.Projects` for full mode; the transitive
// DirectReferences closure of the per-project build targets for affected
// `Projects` mode). The small-test projects are the IsTestProject=true
// and Tier="small" facts; the production set excludes test support by
// the empty-tier rule.
internal static class AffectedRunInputsBuilder
{
    public static AffectedRunInputs Build(
        TestChangeAnalysis testChanges,
        IReadOnlyList<string> solutionProjectDirectories,
        ProjectGraph graph,
        IReadOnlyList<string>? perProjectBuildTargets,
        string tempRoot)
    {
        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(GraphDirectoryOf(tempRoot));

        (List<string> smallTestProjectPaths, HashSet<string> productionProjectPaths, _) =
            CategorizeFacts(facts, repositoryRoot: null);

        IReadOnlySet<string> smallTestedProjects = SmallTestedProjects.Compute(
            smallTestProjectPaths, p => graph.DirectReferences(p));
        IReadOnlySet<string> builtProjects = ComputeBuiltProjects(graph, perProjectBuildTargets);
        return new AffectedRunInputs(
            testChanges, solutionProjectDirectories, smallTestedProjects, productionProjectPaths, builtProjects)
        {
            ProjectsWithFacts = new HashSet<string>(facts.Select(static f => PathHelper.NormalizeAbsolute(f.ProjectPath)), StringComparer.Ordinal),
        };
    }

    // The inputs of the vacuity step (#1120) ride on the run inputs when `--vacuity` asks for it; the run inputs
    // are returned as they are otherwise.
    public static AffectedRunInputs WithVacuity(
        AffectedRunInputs inputs,
        CheckRunOptions options,
        string repositoryRoot,
        string dotnetPath,
        string tempRoot,
        ChangeSet changeSet,
        ProjectGraph graph)
    {
        if (!options.Vacuity)
        {
            return inputs;
        }

        return inputs with { Vacuity = new VacuityInputs(repositoryRoot, dotnetPath, tempRoot, changeSet, graph, options.VacuityBudget) };
    }

    // The full-mode entry point (#345): every `.cs` file of every
    // production project counts as changed with `WholeFile: true`, so the
    // R-080 / R-081 / R-082 rules evaluate over all code (a tail of the
    // change set the affected run never sees). The `ChangedLines` map is
    // built from the Csc-recorded `Sources` of every production project —
    // the same path the compiler was passed — and a project without Csc
    // evidence contributes nothing (its absence is reported as SYT-RUN by
    // `MethodRiskReport.ReportMissingEvidence`, which already gates on
    // `BuiltProjects`). The Csc `Sources` include compiler-generated
    // files under `bin/` and `obj/` (`*.AssemblyInfo.cs`,
    // `GlobalUsings.g.cs`, source-generator output); the affected path
    // never sees them because git diff excludes them, so they are
    // filtered here through `ProductionSources.IsUnderExcludedDirectory`
    // (the same `bin` / `obj` exclusion `ProductionSources.Read` uses on
    // the hand-walked source set). The test projects are categorised the
    // same way `Build` does, through the same helper. `DeletedTests` and
    // `TouchedTestKeys` are empty: full mode has no base and no diff, and
    // the SYT-DELETED notes (`TestChangeAnalysis.ToFindings`) are
    // produced only in affected mode (the caller does not invoke
    // `ToFindings` in full mode).
    public static AffectedRunInputs BuildForFull(
        ProjectGraph graph,
        CscEvidenceIndex evidence,
        string tempRoot,
        string repositoryRoot)
    {
        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(GraphDirectoryOf(tempRoot));

        (List<string> smallTestProjectPaths, HashSet<string> productionProjectPaths, List<string> headProjectFiles) =
            CategorizeFacts(facts, repositoryRoot);

        IReadOnlySet<string> smallTestedProjects = SmallTestedProjects.Compute(
            smallTestProjectPaths, p => graph.DirectReferences(p));
        IReadOnlySet<string> builtProjects = ComputeBuiltProjects(graph, perProjectBuildTargets: null);

        Dictionary<string, ChangedFileLines> files = [with(StringComparer.Ordinal)];
        foreach (string projectPath in productionProjectPaths.Order(StringComparer.Ordinal))
        {
            if (!evidence.TryGet(projectPath, out CscEvidence? entry))
            {
                continue;
            }

            CscCompilationInputs inputs = CscCompilationInputs.From(entry);
            foreach (string sourcePath in inputs.SourcePaths)
            {
                if (!PathHelper.IsUnder(sourcePath, repositoryRoot))
                {
                    continue;
                }

                if (ProductionSources.IsUnderExcludedDirectory(sourcePath, repositoryRoot))
                {
                    continue;
                }

                string relative = PathHelper.ToRepoRelative(sourcePath, repositoryRoot);
                files[relative] = new ChangedFileLines(WholeFile: true, Ranges: []);
            }
        }

        ChangedLines changedLines = new(files, repositoryRoot);
        TestChangeAnalysis testChanges = new(
            DeletedTests: [],
            TouchedTestKeys: new HashSet<string>(StringComparer.Ordinal),
            ChangedLines: changedLines,
            HeadProjectFiles: headProjectFiles);

        IReadOnlyList<string> solutionProjectDirectories = SolutionProjectDirectoriesOf(graph, repositoryRoot);
        return new AffectedRunInputs(
            testChanges, solutionProjectDirectories, smallTestedProjects, productionProjectPaths, builtProjects);
    }

    // The shared categorisation step the two entry points use, including the
    // dedup of facts by normalised project path: a list of small-tier test
    // project paths (absolute, normalised), a set of production project
    // paths (the same form), and — only for the full-mode entry — the
    // head `*.csproj` paths in repo-relative form (the form
    // `CoverageReportReader.Evaluate` takes for the deepest-owner rule).
    // `repositoryRoot` is null when the head list is not needed (the
    // affected-mode path passes its own).
    private static (List<string> SmallTestProjects, HashSet<string> ProductionProjects, List<string> HeadProjectFiles) CategorizeFacts(
        IReadOnlyList<TestProjectFacts> facts,
        string? repositoryRoot)
    {
        Dictionary<string, TestProjectFacts> factsByPath = TestProjectKind.ByNormalizedPath(facts);

        List<string> smallTestProjectPaths = [];
        HashSet<string> productionProjectPaths = [with(StringComparer.Ordinal)];
        List<string> headProjectFiles = [];
        foreach (TestProjectFacts fact in factsByPath.Values)
        {
            if (IsSmallTestProject(fact))
            {
                smallTestProjectPaths.Add(PathHelper.NormalizeAbsolute(fact.ProjectPath));
            }
            else if (TestProjectKind.IsProduction(fact))
            {
                string absolute = PathHelper.NormalizeAbsolute(fact.ProjectPath);
                _ = productionProjectPaths.Add(absolute);
                if (repositoryRoot is not null)
                {
                    headProjectFiles.Add(PathHelper.ToRepoRelative(absolute, repositoryRoot));
                }
            }
        }

        return (smallTestProjectPaths, productionProjectPaths, headProjectFiles);
    }

    // The projects the build actually compiled in this run: every project
    // in the solution graph for `BuildForFull` (one `dotnet build` of the
    // solution compiles them all), the transitive DirectReferences
    // closure of the per-project build targets for affected `Projects`
    // mode (the targets come from `AffectedTestSelection.PerProjectBuildTargets`,
    // the same list `BuildSelection.RunAsync` receives, so a project the
    // test selector drops or the build logger skips does not appear).
    // The targets are normalised through `PathHelper.NormalizeAbsolute`
    // so the closure keys line up with the graph's references.
    private static IReadOnlySet<string> ComputeBuiltProjects(
        ProjectGraph graph,
        IReadOnlyList<string>? perProjectBuildTargets)
    {
        ArgumentNullException.ThrowIfNull(graph);

        if (perProjectBuildTargets is null)
        {
            HashSet<string> all = [with(StringComparer.Ordinal)];
            foreach (string project in graph.Projects)
            {
                _ = all.Add(PathHelper.NormalizeAbsolute(project));
            }

            return all;
        }

        List<string> normalized = [];
        foreach (string target in perProjectBuildTargets)
        {
            normalized.Add(PathHelper.NormalizeAbsolute(target));
        }

        return SmallTestedProjects.Compute(normalized, p => graph.DirectReferences(p));
    }

    // The repo-relative project directories of the solution graph: each
    // project's directory, forward-slashed (the shape
    // `CoverageReportReader.Evaluate` consumes for R-080 in both affected
    // and full mode, the affected-mode caller in
    // `CheckCommand.RunSelectedTestsAsync` and the full-mode caller in
    // `BuildForFull` below). Used by R-080 in
    // `ChangedLinesCoverage.EvaluateFile` to skip a changed `.cs` file
    // whose deepest owning head project is not in the solution graph;
    // a file with no owning project (outside every directory) is unowned:
    // not skipped, and counted when a report measured it or marked
    // not measured otherwise.
    internal static IReadOnlyList<string> SolutionProjectDirectoriesOf(ProjectGraph graph, string repositoryRoot)
    {
        List<string> directories = [];
        foreach (string project in graph.Projects)
        {
            string relative = PathHelper.ToRepoRelative(project, repositoryRoot);
            directories.Add(TestChangeAnalyzer.GetProjectDirectory(relative));
        }

        return directories;
    }

    private static bool IsSmallTestProject(TestProjectFacts fact)
    {
        return TestProjectKind.IsTest(fact)
            && string.Equals(fact.Tier, "small", StringComparison.Ordinal);
    }

    private static string GraphDirectoryOf(string tempRoot) => Path.Combine(tempRoot, "graph");
}
