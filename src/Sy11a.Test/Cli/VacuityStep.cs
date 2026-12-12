using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The vacuity step of `check --affected --vacuity` (#1120, R-103). It runs after the head's tests: it finds the
// new and changed rows (VacuityRows), builds the base commit's production code with the head's test code laid
// over it (BaseTree, BaseTreeBuild), runs the rows' classes there and judges each row by its own TRX result
// (VacuityVerdict). Findings go to the report's list; the return value is the report section.
// Nothing here makes a row "fail on the base" except a Failed result read from a TRX: a build that did not
// complete, a run with no TRX, a row missing from the TRX and a spent time budget are all UNRUN notes.
internal static class VacuityStep
{
    public static async Task<string> RunAsync(
        AffectedRunInputs? inputs,
        IReadOnlyList<TestProject> running,
        IReadOnlyList<ProjectRun> headRuns,
        List<Finding> findings,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(headRuns);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(problems);

        if (inputs?.Vacuity is not { } vacuity)
        {
            return string.Empty;
        }

        (IReadOnlyList<VacuityRow> rows, IReadOnlyList<string> skipped) = CandidateRows(inputs, vacuity, running, headRuns);
        List<VacuityVerdict> verdicts = [];
        if (rows.Count > 0)
        {
            verdicts = await JudgeAsync(rows, running, inputs, vacuity, problems, cancellationToken).ConfigureAwait(false);
            findings.AddRange(VacuityFindings.For(verdicts, vacuity.ChangeSet.BaseSha));
        }

        return VacuityReport.Render(vacuity.ChangeSet.BaseSha, verdicts, running.Any(static p => p.Tier.Tier is "large"), skipped);
    }

    // The rows of the change in the small and medium test projects of the run that reach a touched production
    // project, minus the rows that already fail at the head (they are SYT-FAIL there).
    // The second value names the test projects that hold touched rows but did not run (--tiers or selection):
    // their rows are not judged and the report says so.
    private static (IReadOnlyList<VacuityRow> Rows, IReadOnlyList<string> Skipped) CandidateRows(
        AffectedRunInputs inputs,
        VacuityInputs vacuity,
        IReadOnlyList<TestProject> running,
        IReadOnlyList<ProjectRun> headRuns)
    {
        if (inputs.Changes.Indexes is not { } indexes)
        {
            return ([], []);
        }

        Dictionary<string, string> directoryOf = vacuity.Graph.Projects.ToDictionary(
            static p => p,
            p => TestChangeAnalyzer.GetProjectDirectory(PathHelper.ToRepoRelative(p, vacuity.RepositoryRoot)),
            StringComparer.Ordinal);
        HashSet<string> productionDirectories = new(
            inputs.ProductionProjects.Where(p => directoryOf.ContainsKey(p)).Select(p => directoryOf[p]),
            StringComparer.Ordinal);
        HashSet<string> allDirectories = new(directoryOf.Values, StringComparer.Ordinal);
        HashSet<string> touchedProduction = new(
            vacuity.ChangeSet.ChangedFiles
                .Select(file => TestChangeAnalyzer.DeepestContaining(allDirectories, file))
                .OfType<string>()
                .Where(directory => productionDirectories.Contains(directory)),
            StringComparer.Ordinal);
        Dictionary<string, string> projectOfDirectory = directoryOf.ToDictionary(static e => e.Value, static e => e.Key, StringComparer.Ordinal);
        IReadOnlyList<string> References(string directory)
        {
            return projectOfDirectory.TryGetValue(directory, out string? project)
                ? [.. vacuity.Graph.DirectReferences(project).Where(r => directoryOf.ContainsKey(r)).Select(r => directoryOf[r])]
                : [];
        }

        Dictionary<string, string> tiers = running.ToDictionary(
            static p => TestChangeAnalyzer.GetProjectDirectory(p.RepoRelativePath),
            static p => p.Tier.Tier,
            StringComparer.Ordinal);
        IReadOnlySet<string> eligible = VacuityRows.EligibleTestProjects(tiers, touchedProduction, directory => References(directory));
        IReadOnlyList<VacuityRow> rows = VacuityRows.Compute(
            inputs.Changes.TouchedTestKeys,
            indexes.Base,
            indexes.Head,
            path => indexes.BaseProjectByPath.GetValueOrDefault(path),
            path => indexes.HeadProjectByPath.GetValueOrDefault(path),
            eligible);
        HashSet<string> failedAtHead = [with(global::System.StringComparer.Ordinal), .. headRuns.SelectMany(static r => r.FirstRunTrxResults)
            .Where(static r => r.Outcome is "Failed" && r.MethodKey is not null).Select(static r => r.MethodKey!),];
        IReadOnlyList<string> skipped = SkippedProjects(
            inputs.Changes.TouchedTestKeys, indexes.Head, path => indexes.HeadProjectByPath.GetValueOrDefault(path), tiers.Keys);
        return ([.. rows.Where(row => !failedAtHead.Contains(row.Key))], skipped);
    }

    // The project directories that hold a touched test row at the head but are not among the projects that ran.
    internal static IReadOnlyList<string> SkippedProjects(
        IReadOnlySet<string> touchedKeys,
        IReadOnlyDictionary<string, TestMethodIndex> headIndexes,
        Func<string, string?> headProjectOf,
        IEnumerable<string> runningDirectories)
    {
        HashSet<string> ran = new(runningDirectories, StringComparer.Ordinal);
        return [.. headIndexes
            .Where(entry => entry.Value.Methods.Keys.Any(key => touchedKeys.Contains(key)))
            .Select(entry => headProjectOf(entry.Key))
            .OfType<string>()
            .Where(project => !ran.Contains(project))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),];
    }

    // The base tree's whole life: made, overlaid, used project by project, removed in the finally path.
    internal static async Task<List<VacuityVerdict>> JudgeAsync(
        IReadOnlyList<VacuityRow> rows,
        IReadOnlyList<TestProject> running,
        AffectedRunInputs inputs,
        VacuityInputs vacuity,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(vacuity.Budget);
        try
        {
            foreach (string sweepProblem in await BaseTreeSweep.RunAsync(
                vacuity.RepositoryRoot, vacuity.TempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, cancellationToken).ConfigureAwait(false))
            {
                problems.Add(new ToolProblem("SYT-RUN", sweepProblem));
            }

            BaseTree tree = await BaseTree.CreateAsync(
                vacuity.RepositoryRoot,
                vacuity.TempRoot,
                vacuity.ChangeSet.BaseSha,
                cleanup => problems.Add(new ToolProblem("SYT-RUN", "the vacuity base tree was not removed completely: " + cleanup)),
                budget.Token).ConfigureAwait(false);
            try
            {
                if (OverlayRefusal(paths => tree.Overlay(paths), vacuity, inputs) is { } refusal)
                {
                    return Decide(rows, _ => BaseRunEvidence.NotRun(VacuityUnrunKind.BuildFailed, "the base tree could not be prepared: " + refusal));
                }

                return await RunProjectsAsync(tree, rows, running, vacuity, budget.Token, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await tree.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            string minutes = vacuity.Budget.TotalMinutes.ToString("0.#", CultureInfo.InvariantCulture);
            return Decide(rows, _ => BaseRunEvidence.NotRun(VacuityUnrunKind.TimeGuard, $"the vacuity time budget of {minutes} minutes ran out"));
        }
        catch (Exception ex) when (ex is AffectedException or IOException or UnauthorizedAccessException)
        {
            return Decide(rows, _ => BaseRunEvidence.NotRun(VacuityUnrunKind.BuildFailed, "the base tree could not be made: " + ex.Message));
        }
    }

    // Lays the head's non-production paths over the tree; the refusal text, or null when it worked.
    internal static string? OverlayRefusal(Func<IReadOnlyList<string>, string?> overlay, VacuityInputs vacuity, AffectedRunInputs inputs)
    {
        if (UnknownProjectOwning(vacuity.ChangeSet, vacuity.Graph, vacuity.RepositoryRoot, inputs.ProjectsWithFacts ?? new HashSet<string>(StringComparer.Ordinal)) is { } unknown)
        {
            return $"the project {unknown} has no test facts, so it is neither production nor test and is not taken from the head";
        }

        BaseTreeOverlayPlan plan = OverlayPlanFor(vacuity.ChangeSet, vacuity.Graph, vacuity.RepositoryRoot, inputs.ProductionProjects);
        if (plan.Refused.Count > 0)
        {
            return "refused path " + plan.Refused[0];
        }

        return overlay(plan.HeadPaths);
    }

    // The first graph project without an entry in the facts that owns a changed path; null when there is none.
    // Such a project is not in the production set, so the overlay would silently take it from the head.
    internal static string? UnknownProjectOwning(
        ChangeSet changeSet,
        ProjectGraph graph,
        string repositoryRoot,
        IReadOnlySet<string> projectsWithFacts)
    {
        Dictionary<string, List<string>> projectsOfDirectory = [with(StringComparer.Ordinal)];
        foreach (string project in graph.Projects)
        {
            string directory = TestChangeAnalyzer.GetProjectDirectory(PathHelper.ToRepoRelative(project, repositoryRoot));
            if (!projectsOfDirectory.TryGetValue(directory, out List<string>? shared))
            {
                shared = [];
                projectsOfDirectory[directory] = shared;
            }

            shared.Add(project);
        }

        HashSet<string> directories = projectsOfDirectory.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (string changed in changeSet.ChangedFiles)
        {
            string? owner = TestChangeAnalyzer.DeepestContaining(directories, changed.Replace('\\', '/'));
            if (owner is not null && projectsOfDirectory[owner].Find(p => !projectsWithFacts.Contains(p)) is { } unknown)
            {
                return unknown;
            }
        }

        return null;
    }

    // R-103: production = a graph project without test facts and without a test tier (the run's ProductionProjects).
    // Every other changed path, test-support and e2e-support projects and non-running test projects included, is
    // taken from the head.
    internal static BaseTreeOverlayPlan OverlayPlanFor(
        ChangeSet changeSet,
        ProjectGraph graph,
        string repositoryRoot,
        IReadOnlySet<string> productionProjects)
    {
        Dictionary<string, string> directoryOf = graph.Projects.ToDictionary(
            static p => p,
            p => TestChangeAnalyzer.GetProjectDirectory(PathHelper.ToRepoRelative(p, repositoryRoot)),
            StringComparer.Ordinal);
        string[] production = [.. productionProjects.Where(p => directoryOf.ContainsKey(p)).Select(p => directoryOf[p])];
        return BaseTreeOverlayPlan.Build(changeSet.ChangedFiles, [.. directoryOf.Values], production);
    }

    private static async Task<List<VacuityVerdict>> RunProjectsAsync(
        BaseTree tree,
        IReadOnlyList<VacuityRow> rows,
        IReadOnlyList<TestProject> running,
        VacuityInputs vacuity,
        CancellationToken budgetToken,
        CancellationToken cancellationToken)
    {
        List<VacuityVerdict> verdicts = [];
        int position = 0;
        foreach (IGrouping<string, VacuityRow> group in rows.GroupBy(static r => r.Project, StringComparer.Ordinal).OrderBy(static g => g.Key, StringComparer.Ordinal))
        {
            position++;
            List<VacuityRow> projectRows = [.. group];
            TestProject? project = running.FirstOrDefault(p => string.Equals(TestChangeAnalyzer.GetProjectDirectory(p.RepoRelativePath), group.Key, StringComparison.Ordinal));
            if (project is null)
            {
                verdicts.AddRange(Decide(projectRows, _ => BaseRunEvidence.NotRun(VacuityUnrunKind.BuildFailed, "no test project of the run owns the row")));
                continue;
            }

            IReadOnlyList<BaseRunEvidence> evidence;
            try
            {
                evidence = await EvidenceAsync(tree, project, projectRows, position, vacuity, budgetToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                evidence = [.. projectRows.Select(static _ => BaseRunEvidence.NotRun(VacuityUnrunKind.TimeGuard, "the vacuity time budget ran out"))];
            }

            for (int i = 0; i < projectRows.Count; i++)
            {
                verdicts.Add(VacuityVerdict.Decide(VacuityCandidate.From(projectRows[i]), evidence[i]));
            }
        }

        return verdicts;
    }

    private static List<VacuityVerdict> Decide(IReadOnlyList<VacuityRow> rows, Func<VacuityRow, BaseRunEvidence> evidence) =>
        [.. rows.Select(row => VacuityVerdict.Decide(VacuityCandidate.From(row), evidence(row)))];

    // One project: build it in the tree, run the rows' classes, return the evidence of each row (same order).
    private static async Task<IReadOnlyList<BaseRunEvidence>> EvidenceAsync(
        BaseTree tree,
        TestProject project,
        IReadOnlyList<VacuityRow> rows,
        int position,
        VacuityInputs vacuity,
        CancellationToken cancellationToken)
    {
        string projectInTree = PathHelper.CombineUnderRoot(tree.Root, project.RepoRelativePath);
        BuiltProject built = await BuildWithRecoveryAsync(tree, projectInTree, rows, vacuity, cancellationToken).ConfigureAwait(false);
        if (built.Failure is { } failure)
        {
            return [.. rows.Select(_ => BaseRunEvidence.NotRun(VacuityUnrunKind.BuildFailed, failure))];
        }

        BaseRunEvidence ran = await RunClassesAsync(tree, project, rows, position, vacuity.DotnetPath, vacuity.RepositoryRoot, cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(row => built.RestoredFiles.Contains(row.Path, StringComparer.Ordinal)
            ? BaseRunEvidence.NotRun(VacuityUnrunKind.BuildFailed, built.RestoredDetail)
            : ran),];
    }

    // The build; when the head's test files do not compile against the base, the files the errors name are put
    // back to their base version (removed when new) and the project is built once more. Rows in those files are
    // UNRUN; rows in the other files are still checked. A second failure, or an error outside the overlaid test
    // files, fails the whole project.
    private static async Task<BuiltProject> BuildWithRecoveryAsync(
        BaseTree tree,
        string projectInTree,
        IReadOnlyList<VacuityRow> rows,
        VacuityInputs vacuity,
        CancellationToken cancellationToken)
    {
        BaseBuildResult first = await BaseTreeBuild.BuildAsync(projectInTree, tree.Root, vacuity.DotnetPath, cancellationToken).ConfigureAwait(false);
        if (first.Succeeded)
        {
            return new BuiltProject(Failure: null, RestoredFiles: [], RestoredDetail: string.Empty);
        }

        string detail = BaseBuildErrorClassifier.Describe(first.Errors);
        IReadOnlyList<string>? culprits = CulpritFiles(first.Errors, tree);
        if (culprits is null || culprits.Count is 0 || !rows.Any(row => culprits.Contains(row.Path, StringComparer.Ordinal)))
        {
            return new BuiltProject(detail, [], detail);
        }

        if (tree.RestoreBase(culprits) is { } restoreProblem)
        {
            return new BuiltProject($"{detail}; the base version of the failing files could not be put back: {restoreProblem}", [], detail);
        }

        BaseBuildResult second = await BaseTreeBuild.BuildAsync(projectInTree, tree.Root, vacuity.DotnetPath, cancellationToken).ConfigureAwait(false);
        return second.Succeeded
            ? new BuiltProject(Failure: null, culprits, detail)
            : new BuiltProject($"{detail}; it still failed with those files at their base version: {BaseBuildErrorClassifier.Describe(second.Errors)}", [], detail);
    }

    // The repository-relative paths of the overlaid files the errors name; null when any error names a file that
    // is not one of them (or none): that failure is not the head test files' doing and cannot be cured.
    private static IReadOnlyList<string>? CulpritFiles(IReadOnlyList<BaseBuildError> errors, BaseTree tree)
    {
        IReadOnlyList<string>? files = BaseBuildErrorClassifier.FilesOf(errors);
        if (files is null)
        {
            return null;
        }

        List<string> relative = [];
        foreach (string file in files)
        {
            if (!PathHelper.IsUnder(file, tree.Root))
            {
                return null;
            }

            string path = PathHelper.ToRepoRelative(file, tree.Root);
            if (!tree.OverlaidPaths.Contains(path, StringComparer.Ordinal))
            {
                return null;
            }

            relative.Add(path);
        }

        return relative;
    }

    // Runs the rows' classes in the tree (small tier inside the sandbox, with the tree as its repository root)
    // and reads the TRX link-safely. The exit code only decides whether a TRX is expected; the outcome of a row
    // is read from its own result.
    private static async Task<BaseRunEvidence> RunClassesAsync(
        BaseTree tree,
        TestProject project,
        IReadOnlyList<VacuityRow> rows,
        int position,
        string dotnetPath,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        if (!PathHelper.IsUnder(project.TargetPath, repositoryRoot))
        {
            return BaseRunEvidence.NotRun(VacuityUnrunKind.MissingFromTrx, "the test assembly lies outside the repository");
        }

        string[] classes = [.. rows.Select(static r => ClassOf(r.Key)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        TestRunRequest request = RunRequest(tree.Root, project, classes, position, dotnetPath, repositoryRoot);
        string resultsDirectory = request.ResultsDirectory;
        TestRunResult run = await TestProcessRunner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        if (run.HardKilled)
        {
            return BaseRunEvidence.NotRun(VacuityUnrunKind.MissingFromTrx, "the run hit the tier limit and was killed");
        }

        (IReadOnlyList<TrxTestResult>? results, string? refusal) = TestProjectRunner.TryReadTrx(
            Path.Combine(resultsDirectory, request.TrxFileName), tree.Root, run.ExitCode, [0, 2]);
        if (results is null)
        {
            string why = refusal is null ? string.Create(CultureInfo.InvariantCulture, $"no readable TRX (exit code {run.ExitCode})") : $"the TRX read was refused: {refusal}";
            return BaseRunEvidence.NotRun(VacuityUnrunKind.MissingFromTrx, why);
        }

        return BaseRunEvidence.Ran(results);
    }

    // The run of the base tree's classes: the tree is the run's repository root (the binds, the TRX read), and
    // the real checkout stays the root whose PATH entries the sandbox program's resolution skips (#1219): a
    // bwrap committed in the checkout and reached through its PATH entry (a direnv `<checkout>/bin`) is never
    // the sandbox of the base run, as it is never the sandbox of the head run.
    internal static TestRunRequest RunRequest(string treeRoot, TestProject project, IReadOnlyList<string> classes, int position, string dotnetPath, string repositoryRoot)
    {
        string target = PathHelper.CombineUnderRoot(treeRoot, PathHelper.ToRepoRelative(project.TargetPath, repositoryRoot));
        string resultsDirectory = Path.Combine(treeRoot, "artifacts", "sy11a-test", "vacuity", position.ToString("000", System.Globalization.CultureInfo.InvariantCulture) + "-" + TestRunPlan.SanitizeResultsName(project.Name));
        return new TestRunRequest(dotnetPath, target, resultsDirectory, treeRoot, project.Name, project.Tier, project.Name + ".trx", [], classes, NoCoverage: true, ProgramTrustRoot: repositoryRoot);
    }

    private static string ClassOf(string key)
    {
        int dot = key.LastIndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? key : key[..dot];
    }

    private sealed record BuiltProject(string? Failure, IReadOnlyList<string> RestoredFiles, string RestoredDetail);
}
