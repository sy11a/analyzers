using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// Shared private steps of `check` and `mutate` (case 0002 M3 / M4): the option
// resolution, the repository-root probe, the graph-target probe (#219),
// the temp-root lifecycle, the graph run-dir path, the `dotnet restore` that
// populates the package props the test facts need, the project-graph read
// (with one retry on a stale dir), the sandbox-and-Docker preflight, the
// shared affected-context preparation and the shared affected test-project
// selection. Centralising them keeps the two commands from drifting.
internal static class CommonSteps
{
    // The graph target is the file the user pointed at, or (for a directory) the
    // single .sln/.slnx/.slnf or *.*proj file it contains, resolved through the
    // shared `BuildEntryFile.Resolve` helper (#219, #381). The directory itself
    // never reaches `dotnet build`.
    public static string ResolveGraphTarget(string targetFullPath) => BuildEntryFile.Resolve(targetFullPath);

    // Shared project-graph retry: the reader runs once; on failure the graph
    // dir is reset and the reader runs once more. The second failure
    // propagates to the caller, which writes the mode-specific SY-GRAPH
    // report and exits 2. The read runs in the run's build sandbox
    // (TestGraphRead, #1369 S4-2b); its refusal (SYT-PREFLIGHT) is never
    // retried: the plan is deterministic, and the caller reports it under
    // its own id.
    public static async Task<ProjectGraph> LoadGraphWithRetryAsync(
        string target, string graphDir, string targetsPath,
        string buildWorkingDirectory, TestSandboxDecision sandbox, string dotnetPath,
        CancellationToken cancellationToken)
    {
        _ = Directory.CreateDirectory(graphDir);

        try
        {
            return await TestGraphRead.ReadAsync(
                target, graphDir, targetsPath, buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException ex) when (ex.IsGraphFailure)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync($"retrying after: SY-GRAPH: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            ResetDirectory(graphDir);
            return await TestGraphRead.ReadAsync(
                target, graphDir, targetsPath, buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        }
    }

    // The sandbox is mandatory (S-5): no flag or environment variable turns
    // it off. A small project in the selection without a working bubblewrap
    // is exit 2 before anything is built or run, exactly like the Docker
    // branch. `repositoryRoot` is the checkout the probes' programs are
    // resolved against (#951). The returned problem — #961's refusal text
    // when the ownership check refused the resolved bwrap, else the
    // not-available message — flows to the callers, which report it under
    // their SYT-PREFLIGHT id with exit 2.
    public static async Task<string?> CheckSandboxAndDockerPreflightAsync(
        List<TestProject> testProjects,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        if (testProjects.Exists(p => p.Tier.Tier is "small")
            && await PreflightChecks.BubblewrapProblemAsync(repositoryRoot, cancellationToken).ConfigureAwait(false) is { } problem)
        {
            return problem;
        }

        return testProjects.Exists(p => p.Tier.Tier is "medium" or "large")
            ? await PreflightChecks.DockerProblemAsync(repositoryRoot, cancellationToken).ConfigureAwait(false)
            : null;
    }

    // The run's temp root (#1369 S4-1b): `sy11a-test-<32 hex>` (the shape
    // BaseTreeSweep sweeps), owner-only under the resolved TMPDIR with the
    // gate's TMPDIR refusals (#1422), so it lies at or under /tmp (the
    // restore sandbox's own tmpfs hides it) or under $HOME (closed in the
    // sandbox), and OUTSIDE the repository, by the lint's #1388 rule
    // (AffectedTempRoot.TryCreateOutside): a temp root at or under the
    // repository, a TMPDIR spelled at or under it, or one resolved through
    // a link at or under it is refused. The repository is a writable bind
    // of the restore sandbox, mounted over its /tmp tmpfs, so restore-time
    // repository code could otherwise plant graph facts (*.test.txt,
    // *.ref.txt) into the run's graph dir and forge the selection. Every
    // refusal is a BuildSandboxException the caller reports as
    // SYT-PREFLIGHT, exit 2, with nothing left behind, and so is a TMPDIR
    // that does not exist (#1384, ToolSandboxPlan.MissingTempFolderRefusal).
    public static string CreateTempRoot(string repositoryRoot)
    {
        // #1384: a TMPDIR that does not exist is refused, never created
        // (TryCreateOutside's CreateUnder would make it and leave it).
        if (ToolSandboxPlan.MissingTempFolderRefusal("the run's temp root") is { } missing)
        {
            throw new BuildSandboxException(missing);
        }

        string tempRoot;
        bool outside;
        try
        {
            outside = AffectedTempRoot.TryCreateOutside(repositoryRoot, "sy11a-test-", out tempRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException(
                $"the run's temp root cannot be created in the temp folder {Path.GetTempPath()}: {ex.Message} (decision 0009, #1384)", ex);
        }

        return outside
            ? tempRoot
            : throw new BuildSandboxException(
                $"the temporary directory {tempRoot} lies inside the repository {repositoryRoot}, which the restore sandbox binds writable, so restore-time repository code could plant the run's graph facts there; {AffectedTempRoot.TmpdirHint} (decision 0009, #1388)");
    }

    public static void DeleteTempRoot(string tempRoot) => ToolRunDirectories.Delete(new DirectoryInfo(tempRoot));

    public static void ResetDirectory(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        _ = Directory.CreateDirectory(directory);
    }

    public static string GraphDirectoryOf(string tempRoot) => Path.Combine(tempRoot, "graph");

    // The shared affected-context preparation used by `check --affected`
    // and `mutate --affected` (case 0002 M4, T42). The order matches
    // `check`'s: graph-target resolve (#219), the targets-file check, git
    // changes, test-change analysis, restore, the project-graph read. The
    // result is either the populated `AffectedContext` or a typed
    // `AffectedContextFailure` that carries the kind, the exception or
    // the `BuildResult` and the test-change findings. The shared shape
    // keeps the two commands from drifting: the only command-specific
    // work is the selection (kept in `CheckCommand` / `MutateCommand`
    // because each runs a different `AffectedSelector` client), the
    // preflight (different per command), and the per-pair work. The
    // targets check, the graph-resolve failure, the restore failure and
    // the graph failure carry the same labels in both commands; the
    // caller's mapping to its report writer is what differs. `check`'s
    // pipeline failures (git, test-changes, restore, graph,
    // graph-resolve) write the R-080 / R-073 SARIF report via
    // `WriteGitFailureReport` / `ReportProcessFailure` /
    // `WriteGraphFailureReport` (the graph-resolve failure carries
    // no change set, so its `WriteGraphFailureReport` call passes
    // `changeSet: null`); `mutate`'s failures write the labelled
    // stderr line and exit 2. The pre-flight failures (targets file)
    // have no change set, so the helper writes the labelled stderr
    // line and returns a typed failure; both commands exit 2 with no
    // SARIF. The graph-resolve failure is a pre-flight failure too
    // (no change set) but carries the exception, so the helper does
    // not write the line: `check` writes the SARIF (SY-GRAPH),
    // `mutate` writes the stderr line (SY-GRAPH).
    //
    // `shortCircuitEmptyChangeSet` (#1368 C3, `check` only): a change set
    // with no changed file is Nothing for every graph, so the helper
    // returns the empty change set arm (the change set and its test-change
    // analysis) after the test-change analysis and before the restore and
    // the graph read; `check` writes from it the nothing-affected report its
    // full path writes. The trade-off is accepted (EmptyChangeSet): a
    // restore or graph read that would have failed (exit 2) does not run, so
    // such a run is exit 0, nothing-affected. A git or test-change failure keeps its failure arm,
    // and any non-empty change set goes the full way. `mutate` passes false
    // and keeps today's order.
    public static async Task<AffectedContextResult> PrepareAffectedContextAsync(
        string targetFullPath,
        string tempRoot,
        string repositoryRoot,
        string? baseRefOverride,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        bool shortCircuitEmptyChangeSet,
        CancellationToken cancellationToken)
    {
        string graphTarget;
        try
        {
            graphTarget = ResolveGraphTarget(targetFullPath);
        }
        catch (AffectedException ex)
        {
            return AffectedContextResult.Fail(AffectedContextFailure.GraphResolve(ex));
        }

        string targetsPath = Path.Combine(AppContext.BaseDirectory, "sy11a-test.targets");
        if (!File.Exists(targetsPath))
        {
            await Console.Error.WriteLineAsync(
                $"sy11a-test: targets file not found next to assembly: {targetsPath}",
                cancellationToken)
                .ConfigureAwait(false);
            return AffectedContextResult.Fail(AffectedContextFailure.TargetsFile());
        }

        AffectedStepResult<ChangeSet> changeSetResult = await TryGetChangeSetAsync(repositoryRoot, baseRefOverride, cancellationToken).ConfigureAwait(false);
        if (changeSetResult.Failure is not null)
        {
            return AffectedContextResult.Fail(changeSetResult.Failure);
        }

        AffectedStepResult<TestChangeAnalysis> testChangesResult = await TryGetTestChangesAsync(repositoryRoot, changeSetResult.Value, cancellationToken).ConfigureAwait(false);
        if (testChangesResult.Failure is not null)
        {
            return AffectedContextResult.Fail(testChangesResult.Failure);
        }

        if (shortCircuitEmptyChangeSet && EmptyChangeSet.Holds(changeSetResult.Value))
        {
            return AffectedContextResult.Empty(changeSetResult.Value, testChangesResult.Value);
        }

        TestRestoreOutcome? restoreFailed = await TestRestore.RunAsync(graphTarget, buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        if (restoreFailed is not null)
        {
            return AffectedContextResult.Fail(
                AffectedContextFailure.OfRestore(restoreFailed, changeSetResult.Value, testChangesResult.Value.ToFindings()));
        }

        (ProjectGraph? graph, AffectedException? graphFailure) = await TryLoadGraphAsync(
            graphTarget, tempRoot, targetsPath, buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        if (graph is null)
        {
            return AffectedContextResult.Fail(AffectedContextFailure.Graph(graphFailure!, changeSetResult.Value));
        }

        return AffectedContextResult.Ok(new AffectedContext(graphTarget, targetsPath, changeSetResult.Value, testChangesResult.Value, graph));
    }

    // The shared graph preparation for `mutate --full` (case 0002 M4, T45; R-093):
    // graph-target resolve, the targets-file check, restore, then the
    // project-graph read. `mutate --full` has no change set, so the typed
    // restore / graph failures carry `ChangeSet: null` and `findings: null`
    // -- the labelled-line-and-exit-2 contract still holds. The order
    // matches `PrepareAffectedContextAsync` (targets-file check before
    // restore) so a missing targets file fails before a restore is even
    // attempted. Returns the graph or a typed failure; the caller maps
    // the failure to `WriteStderrLineAndExitAsync` and exits 2.
    public static async Task<(ProjectGraph? Graph, AffectedContextFailure? Failure)> PrepareFullGraphAsync(
        string targetFullPath,
        string tempRoot,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        string graphTarget;
        try
        {
            graphTarget = ResolveGraphTarget(targetFullPath);
        }
        catch (AffectedException ex)
        {
            return (null, AffectedContextFailure.GraphResolve(ex));
        }

        string targetsPath = Path.Combine(AppContext.BaseDirectory, "sy11a-test.targets");
        if (!File.Exists(targetsPath))
        {
            await Console.Error.WriteLineAsync(
                $"sy11a-test: targets file not found next to assembly: {targetsPath}",
                cancellationToken)
                .ConfigureAwait(false);
            return (null, AffectedContextFailure.TargetsFile());
        }

        TestRestoreOutcome? restoreFailed = await TestRestore.RunAsync(graphTarget, buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        if (restoreFailed is not null)
        {
            return (null, AffectedContextFailure.OfRestore(restoreFailed, changeSet: null, findings: null));
        }

        (ProjectGraph? graph, AffectedException? graphFailure) = await TryLoadGraphAsync(
            graphTarget, tempRoot, targetsPath, buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        return graph is null
            ? (null, AffectedContextFailure.Graph(graphFailure!, changeSet: null))
            : (graph, Failure: null);
    }

    // The run's graph read into its graph directory (LoadGraphWithRetryAsync)
    // as a value: the graph, or the failure the caller reports under the
    // failure's own id (SY-GRAPH after the retry, SYT-PREFLIGHT for the build
    // sandbox's refusal, #1369 S4-2b). Exactly one of the two is set. Shared
    // by both modes of `check` and `mutate`.
    public static async Task<(ProjectGraph? Graph, AffectedException? Failure)> TryLoadGraphAsync(
        string graphTarget,
        string tempRoot,
        string targetsPath,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        try
        {
            ProjectGraph graph = await LoadGraphWithRetryAsync(
                graphTarget, GraphDirectoryOf(tempRoot), targetsPath,
                buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
            return (graph, Failure: null);
        }
        catch (AffectedException ex)
        {
            return (null, ex);
        }
    }

    private sealed class AffectedStepResult<T> where T : class
    {
        public T Value { get; }
        public AffectedContextFailure? Failure { get; }

        private AffectedStepResult(T? value, AffectedContextFailure? failure)
        {
            Value = value!;
            Failure = failure;
        }

        public static AffectedStepResult<T> Ok(T value) => new(value: value, failure: null);

        public static AffectedStepResult<T> Fail(AffectedContextFailure failure) => new(value: null, failure: failure);
    }

    private static async Task<AffectedStepResult<ChangeSet>> TryGetChangeSetAsync(
        string repositoryRoot,
        string? baseRefOverride,
        CancellationToken cancellationToken)
    {
        try
        {
            // #1372: the untracked output of an earlier run under the test
            // tool's own artifacts root (coverage, test results) is not a change.
            ChangeSet changeSet = await GitChanges.GetAsync(repositoryRoot, baseRefOverride, CheckReportWriter.ToolName, cancellationToken).ConfigureAwait(false);
            return AffectedStepResult<ChangeSet>.Ok(changeSet);
        }
        catch (AffectedException ex)
        {
            return AffectedStepResult<ChangeSet>.Fail(AffectedContextFailure.Git(ex));
        }
    }

    private static async Task<AffectedStepResult<TestChangeAnalysis>> TryGetTestChangesAsync(
        string repositoryRoot,
        ChangeSet changeSet,
        CancellationToken cancellationToken)
    {
        try
        {
            TestChangeAnalysis testChanges = await TestChangeAnalyzer.DiffAsync(repositoryRoot, changeSet, cancellationToken).ConfigureAwait(false);
            return AffectedStepResult<TestChangeAnalysis>.Ok(testChanges);
        }
        catch (AffectedException ex)
        {
            return AffectedStepResult<TestChangeAnalysis>.Fail(AffectedContextFailure.TestChanges(ex, changeSet));
        }
    }

    // The shared affected test-project selection (R-090, R-080): a
    // `Full` selection runs every test project through the facts
    // reader, the same way `check` does; a `Projects` selection runs
    // the `TestProjectSelector` over the selected paths. Tool
    // problems during selection are written to stderr by the caller
    // and the caller exits 2: a clean empty run on a tool failure is
    // a gate bypass.
    //
    // `changedFiles` is the change set of the run, or null when the
    // caller has none. The policy-only narrowing of #1126 reads it: a
    // change set that touches only the shipped policy narrows today's
    // selection to the owners of the changed policy paths (today's
    // selection narrowed, never replaced - the owners come from today's
    // selection, and a narrowing that would empty the selection keeps
    // today's selection). The narrowing sits behind the seam
    // (`PolicyOnlySelection`), so the caller names no type of its own for
    // it - the command that selects the test projects sits at the SYA0103
    // coupling ceiling and cannot grow a new type reference. A change set
    // that is not policy-only keeps today's selection, and so does a
    // caller that passes no change set (`mutate --affected` keeps today's
    // selection).
    //
    // `graph` and `graphDirectory` are the run's reference graph and its run
    // dir, or null when the caller has none (`mutate` keeps the selection).
    // The analyzer-edge narrowing of #1196 reads them after the policy-only
    // one: a test project reached only through the `Directory.Build.props`
    // analyzer references drops out (`AnalyzerEdgeSelection`, the same seam
    // shape: it only narrows, and unclear evidence keeps the selection).
    //
    // The declared-read widening of #1233 reads the same run dir, after the
    // two narrowings: a test project that declares it reads a changed
    // repository file as text joins the selection, even when no
    // ProjectReference connects it to the changed project (`DeclaredReadSelection`,
    // the same seam shape the other way round: it only widens, and unclear
    // evidence keeps the selection). It comes last because the two narrowings
    // narrow what the ProjectReference graph reaches, and a declared read is
    // no graph edge: a project the narrowings dropped for a graph reason is
    // in the run again when it declares a read of a changed file.
    public static AffectedTestSelection SelectAffectedTestProjects(
        IReadOnlyList<TestProjectFacts> facts,
        AffectedSelection selection,
        string repositoryRoot,
        List<ToolProblem> problems,
        IReadOnlyList<string>? changedFiles = null,
        ProjectGraph? graph = null,
        string? graphDirectory = null)
    {
        AffectedTestSelection today = SelectAffectedTestProjectsCore(facts, selection, repositoryRoot, problems);
        AffectedTestSelection policyNarrowed = changedFiles is null
            ? today
            : PolicyOnlySelection.Apply(today, changedFiles);
        AffectedTestSelection narrowed = AnalyzerEdgeSelection.Apply(policyNarrowed, selection, graph, graphDirectory);
        return DeclaredReadSelection.Apply(narrowed, facts, changedFiles, graphDirectory, repositoryRoot, problems);
    }

    // Today's selection, without the narrowing: the `Full` selection runs
    // every test project through the facts reader, the `Projects` selection
    // runs the `TestProjectSelector` over the selected paths.
    private static AffectedTestSelection SelectAffectedTestProjectsCore(
        IReadOnlyList<TestProjectFacts> facts,
        AffectedSelection selection,
        string repositoryRoot,
        List<ToolProblem> problems)
    {
        if (selection.Kind is AffectedKind.Full)
        {
            List<TestProject> all = TestProjectSelector.Select(facts, allowedProjectPaths: null, repositoryRoot, problems);
            return new AffectedTestSelection(all, ToRunProjectsFull(all), selection.FullReason, PerProjectBuildTargets: null);
        }

        Dictionary<string, SelectedProject> selectedByPath = [with(StringComparer.Ordinal)];
        foreach (SelectedProject selected in selection.Projects)
        {
            selectedByPath[ProcessHelpers.NormalizePath(selected.FullPath)] = selected;
        }

        List<TestProject> testProjects = TestProjectSelector.Select(facts, [with(global::System.StringComparer.Ordinal), .. selectedByPath.Keys], repositoryRoot, problems);
        return new AffectedTestSelection(
            testProjects,
            MapSelectedRunProjects(testProjects, selectedByPath),
            FullReason: null,
            [.. testProjects.Select(p => p.ProjectPath)]);
    }

    // Writes the tool problems to stderr in the same labelled shape
    // `check` uses for its problems list (id, colon, message), so the
    // tool problem on the mutate path looks the same as on the check
    // path. Returns nothing; the caller exits 2.
    public static void ReportToolProblems(IReadOnlyList<ToolProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        if (problems.Count is 0)
        {
            return;
        }

        System.Text.StringBuilder builder = new();
        foreach (ToolProblem problem in problems)
        {
            _ = builder.AppendLine(System.Globalization.CultureInfo.InvariantCulture,
                $"{problem.Id}: {problem.Message}");
        }

        Console.Error.Write(builder.ToString());
    }

    public static IReadOnlyList<RunProject> ToRunProjectsFull(IReadOnlyList<TestProject> testProjects) =>
        [.. testProjects.Select(p => new RunProject(p.Name, p.RepoRelativePath, "full", Via: null))];

    private static IReadOnlyList<RunProject> MapSelectedRunProjects(
        IReadOnlyList<TestProject> testProjects,
        Dictionary<string, SelectedProject> selectedByPath)
    {
        List<RunProject> projects = [];
        foreach (TestProject project in testProjects)
        {
            SelectedProject selected = selectedByPath[ProcessHelpers.NormalizePath(project.ProjectPath)];
            projects.Add(new RunProject(
                project.Name,
                project.RepoRelativePath,
                selected.Reason is SelectionReason.Changed ? "changed" : "dependent",
                selected.Via));
        }

        return projects;
    }
}