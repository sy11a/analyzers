using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.Cli;

internal static class CheckCommand
{
    // The run of #1079: the options carry the run's flags, and
    // `CheckRunOptions.Default` is the run without `--tiers` and without
    // `--no-build` - every tier runs and the tool builds the tree.
    public static async Task<int> RunAsync(
        string? target,
        string? output,
        bool affected,
        string? baseRefOverride,
        CheckRunOptions options,
        CancellationToken cancellationToken)
    {
        // The entry helper captures the working directory once, before the resolution, and
        // it is passed as the working directory to every dotnet invocation, so the build
        // and the graph read see the repository's nuget.config / global.json (as the lint
        // does).
        if (await CliTargetRoot.ResolveEntryAsync(target, "sy11a-test", Console.Error).ConfigureAwait(false) is not { } entry)
        {
            return 2;
        }

        string outputFullPath = CheckReportWriter.Writer.ResolveOutputPath(output, entry.RepositoryRoot);
        string targetsPath = Path.Combine(AppContext.BaseDirectory, "sy11a-test.targets");
        if (!File.Exists(targetsPath))
        {
            await Console.Error.WriteLineAsync($"sy11a-test: targets file not found next to assembly: {targetsPath}", cancellationToken).ConfigureAwait(false);
            return 2;
        }

        // The build logger dll ships next to the tool's own dll (Sy11a.Test.csproj adds
        // a ProjectReference for Sy11a.Gate.BuildLogger; its CopyToOutputDirectory puts
        // the dll in the tool's directory). Without it the `-logger:...` argument is
        // unparseable and `dotnet build` rejects the whole command. The build logger
        // is only used by `check` (for the evidence record that R-080 / R-081 /
        // R-082 read); `mutate` does not need it.
        if (!File.Exists(TestBuild.LoggerAssemblyPath))
        {
            await Console.Error.WriteLineAsync($"sy11a-test: build logger not found next to assembly: {TestBuild.LoggerAssemblyPath}", cancellationToken).ConfigureAwait(false);
            return 2;
        }

        string dotnetPath = DotnetHost.Resolve();

        // #1369 S4-1b: the run owns its temp root and its sandbox decision
        // (TestRunScope); a temp root the gate refuses is the SYT-PREFLIGHT
        // report of the run's mode, with no change set (exit 2).
        using TestRunScope run = TestRunScope.Start(entry.RepositoryRoot);
        if (run.Refusal is { } refusal)
        {
            return CheckReportWriter.WritePreflightFailureReport(
                refusal, affected ? "affected" : "full", changeSet: null, findings: [], outputFullPath, entry.RepositoryRoot);
        }

        if (affected)
        {
            return await RunAffectedAsync(
                entry.TargetFullPath, run.TempRoot, outputFullPath, entry.RepositoryRoot,
                baseRefOverride, entry.WorkingDirectory, run.Sandbox, dotnetPath, options, cancellationToken).ConfigureAwait(false);
        }

        return await RunFullAsync(
            entry.TargetFullPath, run.TempRoot, targetsPath, outputFullPath, entry.RepositoryRoot,
            entry.WorkingDirectory, run.Sandbox, dotnetPath, options, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> RunFullAsync(
        string targetFullPath,
        string tempRoot,
        string targetsPath,
        string outputFullPath,
        string repositoryRoot,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CheckRunOptions options,
        CancellationToken cancellationToken)
    {
        // The graph target, the sandboxed restore and the graph read, each
        // failure written as the full-mode report (CheckPreparation).
        (string? preparedTarget, ProjectGraph? preparedGraph, int? earlyExit) = await CheckPreparation.PrepareFullAsync(
            targetFullPath, tempRoot, targetsPath, outputFullPath, repositoryRoot,
            buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        if (earlyExit is not null || preparedTarget is not { } graphTarget || preparedGraph is not { } graph)
        {
            return earlyExit ?? throw new InvalidOperationException(
                "CheckPreparation.PrepareFullAsync returned no graph without an early exit");
        }

        List<ToolProblem> problems = [];
        List<TestProject> testProjects = TestProjectSelector.Select(
            TestFactsReader.Read(CommonSteps.GraphDirectoryOf(tempRoot)), allowedProjectPaths: null, repositoryRoot, problems);
        if (problems.Count > 0)
        {
            return CheckReportWriter.WriteFinalReport("full", changeSet: null, fullReason: null, selectedRunProjects: [],
                [], problems, nothingAffected: false, buildSeconds: null, outputFullPath, repositoryRoot);
        }

        // The full-mode graph feeds the report-only R-080..R-082 section
        // (#345). The affected-mode path never reads it:
        // `RunAffectedAsync` passes a null context, and the section is
        // gated on the context being non-null (only full mode builds one).
        ReportContext report = new("full", ChangeSet: null, FullReason: null,
            CommonSteps.ToRunProjectsFull(testProjects), UntestedFindings.For(CommonSteps.GraphDirectoryOf(tempRoot), repositoryRoot, limitTo: null), problems, outputFullPath, repositoryRoot);
        return await ExecuteSelectedAsync(
            graphTarget, perProjectBuildTargets: null, affectedInputs: null,
            testProjects, report, buildWorkingDirectory, sandbox, dotnetPath, tempRoot,
            new FullModeReportContext(graph, tempRoot), options, cancellationToken).ConfigureAwait(false);
    }

    // The affected-mode run: the shared affected-context preparation (R-080,
    // R-073), the selection of the affected run, and the run the selection
    // feeds.
    //
    // The shared affected-context preparation (R-080, R-073):
    // graph-target resolve (#219), the targets-file check (which
    // `check` also performs at its outer level ~31-36, so the
    // helper's check is what covers `mutate`), git changes,
    // test-change analysis, restore, the project-graph read. The
    // shared helper returns the populated context or a typed
    // failure. `check` maps the pipeline failures (git,
    // test-change diff, restore, graph) to the SARIF reports
    // (R-080, R-073): `SY-GIT` for a git or test-changes failure
    // (WriteGitFailureReport), `SY-BUILD` for a restore failure
    // (ReportProcessFailure) and `SY-GRAPH` for a graph failure
    // (WriteGraphFailureReport). The graph-resolve failure has no
    // change set yet, so `check` writes the SY-GRAPH SARIF with a
    // null change set; the targets-file pre-flight has no change
    // set either, so the helper's labelled stderr line and exit 2
    // are the whole outcome (no SARIF).
    private static async Task<int> RunAffectedAsync(
        string targetFullPath,
        string tempRoot,
        string outputFullPath,
        string repositoryRoot,
        string? baseRefOverride,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CheckRunOptions options,
        CancellationToken cancellationToken)
    {
        AffectedContextResult prepared = await CommonSteps.PrepareAffectedContextAsync(
            targetFullPath, tempRoot, repositoryRoot, baseRefOverride,
            buildWorkingDirectory, sandbox, dotnetPath, shortCircuitEmptyChangeSet: true, cancellationToken).ConfigureAwait(false);

        if (prepared.Failure is not null)
        {
            return MapAffectedFailureToReport(prepared.Failure, outputFullPath, repositoryRoot);
        }

        // #1368 C3: no changed file - the nothing-affected report, written
        // before the restore and the graph read.
        if (prepared.WriteEmptyChangeSetReport(outputFullPath, repositoryRoot) is int emptyExit)
        {
            return emptyExit;
        }

        AffectedContext context = prepared.Context!;

        (AffectedSelection selection, ProjectGraph? graph, int? earlyExit) =
            await ResolveSelectionForAffectedAsync(
                context, CommonSteps.GraphDirectoryOf(tempRoot), outputFullPath, repositoryRoot).ConfigureAwait(false);

        if (earlyExit is not null)
        {
            return earlyExit.Value;
        }

        // The contract from ResolveSelectionForAffectedAsync: earlyExit is null, so graph is non-null.
        ProjectGraph nonNullGraph = graph ?? throw new InvalidOperationException(
            "ResolveSelectionForAffectedAsync returned null graph without an early exit");

        AffectedRunPlan plan = AffectedRunPlanner.Plan(context, selection, nonNullGraph, tempRoot, outputFullPath, repositoryRoot);
        if (plan.ReportedExitCode is int reported)
        {
            return reported;
        }

        // `BuiltProjects` comes from the per-project build targets the run actually builds (#242).
        AffectedRunInputs runInputs = BuildRunInputs(context, plan.Selected, nonNullGraph, options, repositoryRoot, dotnetPath, tempRoot);

        ReportContext report = new("affected", context.ChangeSet, plan.Selected.FullReason, plan.Selected.SelectedRunProjects, plan.Untested, plan.Problems, outputFullPath, repositoryRoot)
        {
            PolicyOnlyNote = plan.Selected.PolicyOnlyNote,
        };
        return await ExecuteSelectedAsync(
            context.GraphTarget, plan.Selected.PerProjectBuildTargets, runInputs,
            plan.Selected.TestProjects, report, buildWorkingDirectory, sandbox, dotnetPath, tempRoot,
            fullModeContext: null, options, cancellationToken).ConfigureAwait(false);
    }

    // The run inputs of an affected run: the per-project build targets the
    // run actually builds (#242) and the vacuity step's inputs (#1120).
    private static AffectedRunInputs BuildRunInputs(
        AffectedContext context,
        AffectedTestSelection selected,
        ProjectGraph graph,
        CheckRunOptions options,
        string repositoryRoot,
        string dotnetPath,
        string tempRoot)
    {
        IReadOnlyList<string> solutionProjectDirectories = AffectedRunInputsBuilder.SolutionProjectDirectoriesOf(graph, repositoryRoot);
        AffectedRunInputs runInputs = AffectedRunInputsBuilder.Build(
            context.TestChanges, solutionProjectDirectories, graph, selected.PerProjectBuildTargets, tempRoot);
        return AffectedRunInputsBuilder.WithVacuity(runInputs, options, repositoryRoot, dotnetPath, tempRoot, context.ChangeSet, graph);
    }

    // Maps an `AffectedContextFailure` to its check report and exit code
    // (CheckPreparation.WriteFailureReport, R-080, R-073). It stays here
    // because a test reaches it by reflection.
    private static int MapAffectedFailureToReport(
        AffectedContextFailure failure,
        string outputFullPath,
        string repositoryRoot) =>
        CheckPreparation.WriteFailureReport(failure, outputFullPath, repositoryRoot);

    // Resolves the affected selection for an affected run: applies the
    // `AffectedSelector` over the graph, and short-circuits on
    // Nothing-affected. The pre-run report is written from inside this
    // method so the caller does not duplicate it; the returned tuple
    // carries the selection and the project graph the caller needs to
    // build the `AffectedRunInputs` (after the test selection has
    // produced the per-project build targets, #242), and the exit code
    // from the Nothing-affected report (the Nothing-affected path sets
    // the graph to null).
    //
    // `graphDirectory` is the run's graph run dir: the declared-read
    // widening reads the declarations from it.
    private static Task<(AffectedSelection Selection, ProjectGraph? Graph, int? EarlyExit)> ResolveSelectionForAffectedAsync(
        AffectedContext context,
        string graphDirectory,
        string outputFullPath,
        string repositoryRoot)
    {
        AffectedSelection selection = AffectedSelector.Select(repositoryRoot, context.ChangeSet.ChangedFiles, context.Graph);
        if (selection.Kind is AffectedKind.Nothing
            && !DeclaredReadSelection.DeclaresAnyOf(context.ChangeSet.ChangedFiles, graphDirectory, repositoryRoot))
        {
            // S-4: an agent that deletes a whole test project and its solution
            // entry can make the selection Nothing, and the deleted tests would
            // vanish from the report. The notes ride along; the status and its
            // exit code stay NothingAffected.
            //
            // The policy-only narrowing (#1126) does not take this exit: the
            // narrowing is an INTERSECTION with today's selection, so an empty
            // today's selection can only produce an empty one - there is no
            // owner of it to run. A policy-only change set that leaves today's
            // selection empty keeps today's behaviour: this exit, its status
            // and its exit code.
            //
            // A declared read takes the exit away (#1206, #1233): a change
            // set of files that no project owns (a catalog file, a release
            // script) reaches no test project through the ProjectReference
            // graph, so the graph says Nothing while a test project that
            // DECLARES it reads one of those files has to run. The exit is
            // taken only when no declaration covers a changed file; when one
            // does, the run goes on with an empty today's selection and the
            // declared-read widening adds the declaring projects.
            return Task.FromResult<(AffectedSelection Selection, ProjectGraph? Graph, int? EarlyExit)>((selection, null,
                CheckReportWriter.WriteNothingAffectedReport(context.ChangeSet, context.TestChanges.ToFindings(), outputFullPath, repositoryRoot)));
        }

        return Task.FromResult<(AffectedSelection Selection, ProjectGraph? Graph, int? EarlyExit)>((selection, context.Graph, null));
    }

    // Preflight, build, run, report for the selected test projects. The sandbox
    // preflight (small tier, R-071) and the Docker preflight run before any build;
    // the Playwright preflight after the build and before any test runs.
    // `affectedInputs` is the changed-lines map and the solution's project
    // directories (R-080) — null in full mode where there is no base and no
    // coverage / method-risk evaluation runs. `report` bundles the eight
    // shared arguments every check report writes (mode, changeSet, fullReason,
    // selectedRunProjects, findings, problems, outputFullPath, repositoryRoot),
    // so each helper cuts the parameter lists. `fullModeContext` bundles
    // the solution graph and the temp root the report-only R-080..R-082
    // section needs in full mode (#345); the affected-mode path passes
    // null, so the section's gating becomes a single null check.
    // `options` carries the run options of #1079: the tier filter and the
    // no-build flag. `sandbox` is the run's decision the build runs under
    // (#1369 S4-2b): a build step the build sandbox refused is SYT-PREFLIGHT,
    // exit 2, with no build duration.
    private static async Task<int> ExecuteSelectedAsync(
        string buildEntryTarget,
        List<string>? perProjectBuildTargets,
        AffectedRunInputs? affectedInputs,
        List<TestProject> testProjects,
        ReportContext report,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        string tempRoot,
        FullModeReportContext? fullModeContext,
        CheckRunOptions options,
        CancellationToken cancellationToken)
    {
        TierRunPlan plan = PrepareTierPlan(affectedInputs, testProjects, report, options);
        List<TestProject> running = plan.Running;

        int? preflightExit = await CheckSandboxPreflightAsync(running, report.RepositoryRoot, report, cancellationToken).ConfigureAwait(false);
        if (preflightExit is not null)
        {
            return preflightExit.Value;
        }

        // The build step of the run (#1079): the build itself, or — with
        // `--no-build` — the check that the tree the caller built is the tree
        // this run needs. The no-build path never builds: a build output that
        // is not on disk is a SYT-RUN problem that names what to rebuild. The
        // edges its staleness walk skips without failing the run are collected
        // into the report's advisories, and one advisory line names them
        // (report only, #1079). The build runs under the run's sandbox
        // decision; its two failure exits are BuildFailureExit (#1369 S4-2b).
        BuildSelectionResult buildOutcome = options.NoBuild
            ? BuildSelection.Reuse(running, report.RepositoryRoot, report.Advisories)
            : await BuildSelection.RunAsync(
                buildEntryTarget, perProjectBuildTargets, tempRoot, buildWorkingDirectory, sandbox, dotnetPath,
                report.RepositoryRoot, cancellationToken,
                // #1184: an affected run with per-project targets compiles the tree incrementally
                // and forces Csc only for the projects whose evidence is consumed. Full mode and
                // an affected run whose selection is Full keep the --no-incremental evidence build.
                affectedInputs is not null && perProjectBuildTargets is not null
                    ? ForcedCscSet.Compute(affectedInputs, running, report.RepositoryRoot)
                    : null).ConfigureAwait(false);
        if (BuildFailureExit(buildOutcome, report) is int buildExit)
        {
            return buildExit;
        }

        // Thread the other-configuration builds the records captured into `ReportContext`
        // so every final report written after the build lists them (the evidence-problem,
        // Playwright-preflight and run-tests-and-report exits funnel through `WriteReport`).
        report = report with { OtherConfigurations = buildOutcome.OtherConfigurations };

        int? postBuildExit = PostBuildStage(buildOutcome, options, running, report);

        // The coalesce is the stage's exit decision: a blocked run returns
        // the report the stage already wrote; otherwise the tests run with
        // the build duration the run carried.
        return postBuildExit ?? await RunTestsAndReportAsync(
            report, testProjects, plan, affectedInputs, buildOutcome.Evidence, dotnetPath,
            BuildSecondsOf(options, buildOutcome), fullModeContext, cancellationToken).ConfigureAwait(false);
    }

    // The memory thresholds the clamp changed are named in the run's notes:
    // the project, the value the consumer gave and the value the run used.
    // The notes ride the report's advisory list; they never fail the gate.
    private static void CollectMemoryNotes(TierRunPlan plan, ReportContext report)
        => report.Advisories.AddRange(plan.MemoryNotes());

    // The build duration is there exactly when a build ran: with
    // `--no-build` there is no build to measure.
    private static double? BuildSecondsOf(CheckRunOptions options, BuildSelectionResult buildOutcome)
        => options.NoBuild ? null : buildOutcome.Seconds;

    // The stage of the run right after the build (#1079): the run is either
    // blocked here or it goes on to the tests. Blocked means one of the two
    // exits that follow the build — the rejected-evidence fail-closed exit
    // (SY-BUILDLOG) or the Playwright preflight exit — and each writes its
    // final report itself; the null exit means the run goes on. The build
    // duration of the two exits applies the same no-build rule
    // (`BuildSecondsOf`) the run-and-report step applies.
    private static int? PostBuildStage(
        BuildSelectionResult buildOutcome,
        CheckRunOptions options,
        List<TestProject> running,
        ReportContext report)
    {
        double? buildSeconds = BuildSecondsOf(options, buildOutcome);

        // Per M3 plan 2026-10-12: a rejected evidence record (SY-BUILDLOG) is
        // fail-closed - the run stops before any test runs, like the Playwright
        // preflight. A missing or unreadable record would let a build with no Csc
        // input reach the tests: the Csc numbers would be made up. The
        // `--no-build` path fails closed the same way: the build outputs the
        // run needs are not on disk.
        if (buildOutcome.EvidenceProblems.Count > 0)
        {
            report.Problems.AddRange(buildOutcome.EvidenceProblems);
            return WriteReport(report, buildSeconds);
        }

        string? playwrightProblem = PreflightChecks.PlaywrightProblem(running);
        if (playwrightProblem is null)
        {
            return null;
        }

        report.Problems.Add(new ToolProblem("SYT-PREFLIGHT", playwrightProblem));
        return WriteReport(report, buildSeconds);
    }

    // Tests, coverage, report sections, final report — the part of
    // `ExecuteSelectedAsync` that runs after every preflight has passed.
    // The affected-mode rules reach here: R-080 (changed-lines coverage),
    // then R-081 / R-082 (CRAP and complex-method-without-small-tests) from
    // the same Csc evidence the build logger produced. `evidence` is the
    // BuildSelectionResult's index and is read in both modes: the R-080
    // / R-081 / R-082 calls gate on `affectedInputs` being non-null, but
    // the report-only small-candidates section (R-086) is fed from it
    // every time, full or affected. The shared write arguments live in
    // `report` (see `ExecuteSelectedAsync`); `fullModeContext` is only
    // used by the report-only R-080..R-082 section in full mode (#345);
    // the affected-mode path passes null, so the section's gating
    // becomes a single null check.
    // `testProjects` is the selection and `plan` the prepared run of #1079
    // (the tier filter and the no-build flag): the run reads the projects
    // that ran, the rules and the coverage classification read the
    // selection — the classification must not mistake a changed file of a
    // skipped tier's test project for a production gap, so only the run is
    // partial, never the classification. The tier filter and the no-build
    // flag decide nothing here: their facts arrive prepared, so this
    // method stays the pipeline it was before them.
    private static async Task<int> RunTestsAndReportAsync(
        ReportContext report,
        List<TestProject> testProjects,
        TierRunPlan plan,
        AffectedRunInputs? affectedInputs,
        CscEvidenceIndex evidence,
        string dotnetPath,
        double? buildSeconds,
        FullModeReportContext? fullModeContext,
        CancellationToken cancellationToken)
    {
        // The test run of the plan (#1077): the plan runs its projects
        // (up to `--parallel` at once) and the outcomes are merged into the
        // shared findings and problems in the plan's order. The outcome
        // carries the runs and the wall time of the run, and it is handed
        // to the report sections below, so nothing is kept between the run
        // and the report. A cancelled run (a SIGTERM during the run) has no
        // outcome: the report goes out with what the run collected — the
        // findings and the problems of the projects that finished and the
        // run's own SYT-TIMEOUT, which names the cancellation.
        TestRunOutcome? outcome = await plan.RunCatchingCancellationAsync(
            report.RepositoryRoot, dotnetPath, affectedInputs?.Changes.TouchedTestKeys,
            report.Findings, report.Problems, cancellationToken).ConfigureAwait(false);
        if (outcome is null)
        {
            return WriteCancelledReport(report, buildSeconds);
        }

        IReadOnlyList<ProjectRun> projectRuns = outcome.Runs;

        // The coverage findings of the run (R-080). A full run has no base:
        // its coverage is the report-only full-mode section, so it has no
        // coverage findings here. The classification reads the SELECTION,
        // not the projects that ran (#1079): a changed file of a skipped
        // tier's test project is a test-project file, not a production gap
        // — only the run is partial.
        IReadOnlyList<Finding> coverageFindings = EvaluateCoverageRule(report, testProjects, projectRuns, affectedInputs);

        // The tier filter and the no-build flag (#1079): the coverage
        // downgrade, the not-checked entries and the exclude fact the rules
        // read all come out of the prepared plan (`TierSeam`), so this step
        // decides nothing about the filter itself.
        TierSeam(report, coverageFindings, plan, testProjects);

        // CRAP (R-081) and complex method without small tests (R-082) from
        // the Csc evidence the build logger produced, right after R-080.
        EvaluateMethodRiskRules(report, affectedInputs, projectRuns, evidence, plan, cancellationToken);

        // The pyramid (R-085), the small-candidates list (R-086) and the slowest
        // tests (R-087) are report only: they never change the exit code, the
        // status or the SARIF. They render when at least one test project
        // actually ran. The R-080..R-082 section (#345) is the same shape:
        // report only, rendered with the others, gated on at least one test
        // project ran, and only in full mode (affected mode already feeds the
        // rules its real change set; only the full path passes a non-null
        // `fullModeContext`, so the null check is enough).
        string reportSections = TierRunPlan.ReportSections(outcome, report.Mode, evidence, report.RepositoryRoot, cancellationToken);
        reportSections += FullModeSection(testProjects, plan, projectRuns, evidence, fullModeContext, report.RepositoryRoot, cancellationToken);

        // A filtered run says which tiers ran — but only when the filter
        // actually left a project out: a filter that excluded nothing
        // skipped no tier, so there is no skipped tier to name (the same
        // exclude-nothing fact as the seam above, #1079).
        reportSections += plan.TierSection(testProjects);

        // The vacuity step (#1120, R-103): the new and changed rows against the base commit's production code.
        reportSections += await VacuityStep.RunAsync(
            affectedInputs, plan.Running, projectRuns, report.Findings, report.Problems, cancellationToken).ConfigureAwait(false);

        return WriteReport(report, buildSeconds, reportSections);
    }

    // The report-only R-080..R-082 section of a full run (#345, #1079).
    // The section is rendered in every full run, also when the run checked
    // none of the R-081 / R-082 rules (no build evidence, a tier filter
    // that left projects out): the R-080 table of the section (the
    // changed-lines coverage over all the code) is measured without the
    // build evidence, so dropping the whole section dropped a table that
    // was there to stay (#1079). The two rules that need the compiler
    // inputs find no violation of theirs without it, and the report's
    // `## Not checked` section names them and the reason. Under
    // `--no-build` the R-080 table is not measurable either (the
    // changed-lines map comes from the Csc evidence, and none is on disk):
    // it says it is not checked in place instead of reading `None.` from
    // an empty map, and the `## Not checked` section names it with the
    // same reason (`CollectNotChecked`).
    //
    // `selection` is the SELECTION of the run, not the running set: the
    // R-080 classification reads it (a changed file of a skipped tier's
    // test project is a test-project file, not a production gap), so the
    // section classifies like the affected-mode path does. The tier facts
    // (`plan.NoBuild`, `plan.Tiers`, `plan.FilterExcludes`) go with it:
    // they decide, in the section and in the report's `## Not checked`
    // section alike, whether the R-081 / R-082 rules are checked at all.
    private static string FullModeSection(
        IReadOnlyList<TestProject> selection,
        TierRunPlan plan,
        IReadOnlyList<ProjectRun> projectRuns,
        CscEvidenceIndex evidence,
        FullModeReportContext? fullModeContext,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        if (fullModeContext is null)
        {
            // The affected-mode path feeds the rules its real change set, so
            // it has no full-mode section.
            return string.Empty;
        }

        return FullRuleReport.Build(
            selection, projectRuns, evidence, fullModeContext.Graph, fullModeContext.TempRoot, repositoryRoot, plan.NoBuild, plan.Tiers, plan.FilterExcludes, cancellationToken);
    }

    // The tier seam of a filtered run (#1079), as one call: the shared
    // exclude fact, the coverage downgrade and the not-checked entries go
    // out together, so every consumer reads the same fact.
    private static void TierSeam(
        ReportContext report,
        IReadOnlyList<Finding> coverageFindings,
        TierRunPlan plan,
        List<TestProject> testProjects)
    {
        // The one fact both halves of the seam read (#1079): did the filter
        // leave a selected project out — fewer projects ran than were
        // selected. A filter that excluded nothing (e.g. `--tiers
        // small,medium` with no large project selected) measured the coverage
        // of the whole selection: the coverage rule stays enforced as it is,
        // and the R-081 / R-082 rules are checked (`MethodRiskReport.NotChecked`
        // reads the same fact, so the rules cannot disagree). The prepared
        // plan carries the fact, so the seam and the rules read one value.
        CoverageDowngrade coverage = DowngradeCoverage(coverageFindings, plan.Tiers, testProjects);
        report.Findings.AddRange(coverage.Findings);
        CollectNotChecked(report, coverage, plan);
    }

    // The coverage rule of an affected run (R-080): the changed-lines
    // coverage over the runs. The findings come back as a list of their own:
    // the tier filter decides what the report carries (see
    // `DowngradeCoverage`), and the report takes the findings the decision
    // returns, in the same place the rule produced them.
    // A full run has no base, so there is no changed-lines map to evaluate
    // against: the rule adds no finding there. `solutionProjectDirectories`
    // reaches the rule from the graph read: a changed .cs file whose deepest
    // owning project is not in the solution graph is skipped (counts nowhere,
    // no note). `testProjects` is the SELECTION: it is the classification set
    // (which changed files are test-project files); only the reports come
    // from what ran.
    private static List<Finding> EvaluateCoverageRule(
        ReportContext report,
        List<TestProject> testProjects,
        IReadOnlyList<ProjectRun> projectRuns,
        AffectedRunInputs? affectedInputs)
    {
        if (affectedInputs is null)
        {
            // A full run has no base: no changed-lines map, no coverage
            // findings.
            return [];
        }

        TestChangeAnalysis changes = affectedInputs.Changes;

        IReadOnlyList<string> runDirectories = [.. projectRuns.Select(static run => run.ResultsDirectory)];

        List<Finding> coverageFindings = [];
        CoverageReportReader.Evaluate(
            runDirectories, report.RepositoryRoot, changes.ChangedLines, testProjects,
            changes.HeadProjectFiles, affectedInputs.SolutionProjectDirectories, coverageFindings, report.Problems);
        return coverageFindings;
    }

    // The rules the run did not check, with the reason why (#1079): the
    // coverage rule of a run whose tier filter left selected projects out,
    // and the R-081 / R-082 rules of a run with no build evidence or with
    // the same kind of partial filter. A full run under `--no-build` adds
    // the R-080 table of the report-only section: its changed-lines map
    // comes from the Csc evidence, and none is on disk, so the table is
    // not measurable - the entry names it with the same established
    // reason the R-081 / R-082 entries carry (the no-build reason wins
    // when a tier filter would also have applied, the same precedence
    // `MethodRiskReport.NotChecked` uses). Both decisions read the one
    // fact the prepared plan carries (`FilterExcludes`), so the rules cannot
    // disagree about whether the run was partial. The entries ride on the
    // report (its `## Not checked` section), so a reader sees the gap
    // instead of a silent pass.
    private static void CollectNotChecked(
        ReportContext report,
        CoverageDowngrade coverage,
        TierRunPlan plan)
    {
        if (report.Mode is "full" && plan.NoBuild)
        {
            report.NotChecked.Add(new NotCheckedRule("SYT-COVERAGE", MethodRiskReport.NoBuildReason));
        }
        else if (coverage.Note is { } coverageNote)
        {
            report.NotChecked.Add(new NotCheckedRule("SYT-COVERAGE", coverageNote));
        }

        report.NotChecked.AddRange(MethodRiskReport.NotChecked(plan.NoBuild, plan.Tiers, plan.FilterExcludes));
    }

    // CRAP (R-081) and complex method without small tests (R-082) from
    // the Csc evidence the build logger produced, right after R-080.
    // `evidence` is the same BuildSelectionResult.Evidence index; full
    // mode never reaches here because `affectedInputs` is null. The tier
    // filter and the no-build flag decide whether the rules are checked at
    // all (`MethodRiskReport.NotChecked`); this call passes the prepared
    // plan's values together, so the rules, the coverage downgrade and the
    // report agree.
    private static void EvaluateMethodRiskRules(
        ReportContext report,
        AffectedRunInputs? affectedInputs,
        IReadOnlyList<ProjectRun> projectRuns,
        CscEvidenceIndex evidence,
        TierRunPlan plan,
        CancellationToken cancellationToken)
    {
        if (affectedInputs is null)
        {
            // A full run has no change set: the rules are not evaluated
            // there (the report-only section does that instead).
            return;
        }

        MethodRiskReport.Evaluate(
            affectedInputs, projectRuns, evidence, report.RepositoryRoot,
            report.Findings, report.Problems, cancellationToken, plan.NoBuild, plan.Tiers, plan.FilterExcludes);
    }

    // The SYT-COVERAGE downgrade of a filtered run (#1079), as one pure
    // function: the coverage findings of the run, the tier filter and the
    // selection go in, the findings to report and the note the report
    // carries come out. No console, no clock, no I/O.
    //
    // Under a partial tier filter the coverage was measured on the tiers
    // that ran, so the verdict is not the verdict of the full run: the
    // coverage findings stay in the report, one per file, and their level
    // becomes a note, so the run does not fail on a partial measurement. The
    // note says where the rule is enforced; it rides on the partial run
    // itself, whether or not the run produced coverage findings (a full-mode
    // run has none). Under every tier (no filter) the findings are the ones
    // the run measured and there is no note: the rule is enforced as it is.
    //
    // The downgrade applies only when the filter left a selected project out
    // (#1079): fewer projects ran than were selected. A filter that excluded
    // nothing measured the coverage of the whole selection, so the rule stays
    // enforced as it is.
    internal static CoverageDowngrade DowngradeCoverage(
        IReadOnlyList<Finding> findings,
        TestTierFilter? filter,
        IReadOnlyList<TestProject> selected)
    {
        ArgumentNullException.ThrowIfNull(findings);

        if (filter is null || !TierRunPlan.FilterExcludesProjects(filter, selected))
        {
            return new CoverageDowngrade(Findings: findings, Note: null);
        }

        List<Finding> downgraded = [.. findings];
        for (int index = 0; index < downgraded.Count; index++)
        {
            Finding finding = downgraded[index];
            if (string.Equals(finding.RuleId, "SYT-COVERAGE", StringComparison.Ordinal)
                && !string.Equals(finding.Level, "note", StringComparison.Ordinal))
            {
                downgraded[index] = finding with { Level = "note" };
            }
        }

        return new CoverageDowngrade(
            downgraded,
            $"coverage measured on {filter.Names} only, enforced in the full-tier run");
    }

    // The downgrade without the selection: nothing is known to be excluded,
    // so the coverage rule stays enforced. The run path always has the
    // selection and uses the overload above.
    internal static CoverageDowngrade DowngradeCoverage(
        IReadOnlyList<Finding> findings,
        TestTierFilter? filter)
        => DowngradeCoverage(findings, filter, selected: []);

    // The deleted-tests notes (R-073) reach every check report, even when
    // nothing else ran; an affected-mode input carries them, full mode
    // passes null and adds nothing.
    private static void CollectDeletedTests(AffectedRunInputs? affectedInputs, ReportContext report)
    {
        if (affectedInputs is null)
        {
            return;
        }

        report.Findings.AddRange(affectedInputs.Changes.ToFindings());
    }

    // The sandbox / Docker preflight (small tier, R-071) and its report
    // path: a failure adds `SYT-PREFLIGHT` and writes the final report
    // with the exact pre-run snapshot of `findings` and `problems`
    // (buildSeconds is null because no build ran yet).
    private static async Task<int?> CheckSandboxPreflightAsync(
        List<TestProject> testProjects,
        string repositoryRoot,
        ReportContext report,
        CancellationToken cancellationToken)
    {
        string? preflightProblem = await CommonSteps.CheckSandboxAndDockerPreflightAsync(testProjects, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (preflightProblem is null)
        {
            return null;
        }

        report.Problems.Add(new ToolProblem("SYT-PREFLIGHT", preflightProblem));
        return WriteReport(report, buildSeconds: null);
    }

    // The run's preparation before its preflights (ExecuteSelectedAsync).
    private static TierRunPlan PrepareTierPlan(
        AffectedRunInputs? affectedInputs,
        List<TestProject> testProjects,
        ReportContext report,
        CheckRunOptions options)
    {
        // The deleted tests (R-073) are reported whether or not anything runs;
        // every exit below carries them. They are notes: they never fail the gate.
        CollectDeletedTests(affectedInputs, report);

        // The tier filter and the no-build flag of the run, prepared once
        // (#1079): the projects that run, the one fact every consumer reads
        // (did the filter leave a selected project out?) and the note the
        // report carries. The selection stays as it is: the run step takes
        // only the projects of the tiers that run. The preflights take them
        // too: a project that does not run needs neither the sandbox nor
        // Docker.
        TierRunPlan plan = TierRunPlan.Prepare(testProjects, options);
        CollectMemoryNotes(plan, report);

        return plan;
    }

    // The two failure exits of the build step (#1369 S4-2b): a step the
    // build sandbox refused is SYT-PREFLIGHT with no build duration, a
    // failed build SY-BUILD; null when the run goes on.
    private static int? BuildFailureExit(BuildSelectionResult buildOutcome, ReportContext report)
    {
        if (buildOutcome.SandboxRefusal is { } buildRefusal)
        {
            report.Problems.Add(new ToolProblem("SYT-PREFLIGHT", buildRefusal));
            return WriteReport(report, buildSeconds: null);
        }

        return buildOutcome.FailedBuild is null ? null : ReportBuildFailure(buildOutcome, report);
    }

    // The SY-BUILD failure-report path. Called only when `buildOutcome.FailedBuild`
    // is non-null, so the `!` is safe: the helper mirrors `ReportProcessFailure`'s
    // non-null `failed` parameter and lets the orchestrator stay under its CC cap.
    private static int ReportBuildFailure(BuildSelectionResult buildOutcome, ReportContext report)
    {
        return CheckReportWriter.ReportProcessFailure(
            "build", report.Mode, report.ChangeSet, report.FullReason, report.SelectedRunProjects,
            report.Findings, report.Problems, buildOutcome.FailedBuild!, buildOutcome.Seconds,
            report.OutputFullPath, report.RepositoryRoot, report.PolicyOnlyNote ?? string.Empty);
    }

    // The shared "write a check report and return the exit code" call every
    // `ExecuteSelectedAsync` exit point uses: it spreads the eight `report`
    // fields into `WriteFinalReport` and adds `nothingAffected: false` and
    // the optional `reportSections` so the callers stay at one line each.
    // `reportSections` defaults to "" for the early-exit paths that have
    // nothing to append after MarkdownReport.Render (R-085 / R-086 / R-087
    // and the full-mode R-080..R-082 section are produced only on the happy
    // path through `RunTestsAndReportAsync`). `OtherConfigurations` rides
    // along on `report` for the three exits that run after the build; the
    // sandbox-preflight exit runs before the build and has no list yet.
    // `Advisories` ride along the same way: the report-only signals of the
    // run (the skipped edges of the `--no-build` staleness walk, #1079),
    // listed under the report's "Advisory (not gated)" heading, never a
    // problem and never a gate failure.
    // `PolicyOnlyNote` rides along the same way: the line that names the
    // policy-only narrowing of #1126 ("policy-only change: N projects
    // instead of M") comes first, before the report's own sections. Every
    // other change has no such line - its report line is today's line.
    private static int WriteReport(ReportContext report, double? buildSeconds, string reportSections = "")
    {
        return CheckReportWriter.WriteFinalReport(report.Mode, report.ChangeSet, report.FullReason, report.SelectedRunProjects,
            report.Findings, report.Problems, nothingAffected: false, buildSeconds,
            report.OutputFullPath, report.RepositoryRoot, SectionsText(report, reportSections), report.OtherConfigurations, Sections(report));
    }

    // The report of a run that was cancelled (a SIGTERM during the run):
    // the report `WriteReport` writes, with the exit code of a cancelled
    // run (see `CheckReportWriter.WriteCancelledReport`).
    private static int WriteCancelledReport(ReportContext report, double? buildSeconds)
    {
        return CheckReportWriter.WriteCancelledReport(report.Mode, report.ChangeSet, report.FullReason, report.SelectedRunProjects,
            report.Findings, report.Problems, buildSeconds,
            report.OutputFullPath, report.RepositoryRoot, SectionsText(report, reportSections: string.Empty), report.OtherConfigurations, Sections(report));
    }

    // The optional lists of the report: the rules the run did not check
    // and the advisory list. The advisory list rides along only when it
    // holds something: an empty list would add an empty "sy11a.advisory"
    // array to the SARIF, and a report with nothing to advise carries none.
    private static CheckReportSections? Sections(ReportContext report)
    {
        IReadOnlyList<AdvisorySignal>? advisory = report.Advisories.Count is 0 ? null : report.Advisories;
        return report.NotChecked.Count is 0 && advisory is null
            ? null
            : new CheckReportSections(Settings: null, NotChecked: report.NotChecked, Advisory: advisory);
    }

    // The Markdown after the report: the policy-only line comes first (it
    // names the selection the run made), before the report's own sections.
    private static string SectionsText(ReportContext report, string reportSections)
        => report.PolicyOnlyNote is { } note ? note + reportSections : reportSections;

    // Bundle of the eight shared arguments every check report writes
    // (`WriteFinalReport` / `ReportProcessFailure`), so each helper that
    // has to write a report reads them off the record instead of taking
    // eight positional parameters (#345 fix 6). `Findings` and
    // `Problems` are mutable lists the helpers append into (R-073
    // deleted-tests notes, SYT-PREFLIGHT tool problems, SY-BUILD tool
    // problems); the rest are read-only inputs the report writes
    // verbatim. `OtherConfigurations` is set after the build (the
    // `OtherConfigurations` is only known then) via `with`, and is
    // forwarded by `WriteReport` to `WriteFinalReport` so the
    // evidence-problem, Playwright-preflight and run-tests-and-report
    // exits all list the other-configuration builds.
    // `NotChecked` are the rules the run did not enforce, with the reason
    // why (#1079: the coverage rule of a run whose tiers were filtered, and
    // the R-081 / R-082 rules of a run with no build evidence or with a
    // partial tier filter). It is a list the run fills as it learns what it
    // did not check, so the entries of the different rules ride along
    // together; it is a property and not a constructor argument, so the
    // record keeps the shape the other callers build it with.
    // `Advisories` is the same kind of rider for the report-only signals
    // (#1079): the `--no-build` staleness walk adds one advisory line for
    // the edges it skipped, and `WriteReport` hands the list to the
    // report's "Advisory (not gated)" section; nothing in it fails the
    // gate.
    // `PolicyOnlyNote` is the rider of the policy-only narrowing (#1126):
    // the line that names the narrowing rides along on every report the
    // run writes after the selection, and a change that is not policy-only
    // has none (its report line is today's line).
    private sealed record ReportContext(
        string Mode,
        ChangeSet? ChangeSet,
        string? FullReason,
        IReadOnlyList<RunProject> SelectedRunProjects,
        List<Finding> Findings,
        List<ToolProblem> Problems,
        string OutputFullPath,
        string RepositoryRoot,
        IReadOnlyList<RunOtherConfiguration>? OtherConfigurations = null)
    {
        public List<NotCheckedRule> NotChecked { get; init; } = [];

        public List<AdvisorySignal> Advisories { get; init; } = [];

        // The policy-only line of the narrowing (#1126): "policy-only
        // change: N projects instead of M". Null for every change that is
        // not policy-only: such a change keeps today's report line.
        public string? PolicyOnlyNote { get; init; }
    }

    // Bundle of the two values the report-only R-080..R-082 section needs
    // in full mode (#345), so the affected-mode path (which has neither)
    // threads one nullable parameter instead of two, and the section's
    // gating becomes a single null check inside `RunTestsAndReportAsync`.
    private sealed record FullModeReportContext(ProjectGraph Graph, string TempRoot);

    // What the SYT-COVERAGE downgrade decided (#1079): `Findings` are the
    // coverage findings the report carries (the ones the run measured, or
    // the same findings downgraded to notes under a partial tier filter),
    // and `Note` is the line the report carries with them (null when every
    // tier ran: the rule was enforced, so there is nothing to report as
    // not checked; the line of a partial run, whose coverage rule was not
    // enforced).
    internal sealed record CoverageDowngrade(IReadOnlyList<Finding> Findings, string? Note);
}
