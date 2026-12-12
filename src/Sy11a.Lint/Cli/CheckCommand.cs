using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli;

internal static class CheckCommand
{
    public static async Task<int> RunAsync(
        string? target,
        string? output,
        bool affected,
        bool selfPolicy,
        string? baseRefOverride,
        CancellationToken cancellationToken)
    {
        // Per M4 review 2 should-fix 1: the entry helper captures the lint's current directory
        // before the resolution, and the captured directory is passed as the working directory
        // to every dotnet invocation (BuildRunner, ProjectGraph reader, TrustRoots). The
        // build, nuget locals, and --list-sdks all need to see the repository's
        // nuget.config / global.json; running them from a temp directory ignores both.
        // The capture must stay BEFORE tempRoot is created (different dir).
        if (await CliTargetRoot.ResolveEntryAsync(target, "sy11a-lint", Console.Error).ConfigureAwait(false) is not { } entry)
        {
            return 2;
        }

        string outputFullPath = LintReportFile.ResolveOutputPath(output, entry.RepositoryRoot);
        if (await ReportToolTargetsProblemAsync(AppContext.BaseDirectory, Console.Error).ConfigureAwait(false))
        {
            return 2;
        }

        // Render once here (file read + git rev-parse HEAD) so every report
        // path below carries the same advisory summary.
        string mutationSummaryMarkdown = await MutateSummaryWriter.RenderAsync(entry.RepositoryRoot, cancellationToken).ConfigureAwait(false);

        string spelledTempDirectory = Path.GetTempPath();
        if (await CreateRunTempRootAsync(spelledTempDirectory).ConfigureAwait(false) is not { } tempRoot)
        {
            return 2;
        }

        try
        {
            // #1379: a temp root at or under the repository or the build
            // working directory (both writable binds of the restore and the
            // build sandboxes), by its lexical or its real path, or a TMPDIR
            // spelled at or under one, is refused before anything is written
            // into it; the packages root is checked before the restore
            // (RestoreHomeBinds.Prepare), once the trust roots know it.
            if (RunTempRootPlacement.CheckModeRefusal(tempRoot, entry.RepositoryRoot, entry.WorkingDirectory, spelledTempDirectory) is { } placementRefusal)
            {
                await Console.Error.WriteLineAsync($"SY-SANDBOX: {placementRefusal}", CancellationToken.None).ConfigureAwait(false);
                await Console.Error.WriteLineAsync("sy11a-lint: could not check", CancellationToken.None).ConfigureAwait(false);
                return 2;
            }

            // Issue #459: a --no-incremental build of Sy11a.Lint cleans the
            // tool's own folder; a changed copy is SY-TRUST (this catches a
            // change that stays, not one restored before the compare).
            RunTargetsCopy runTargets = RunTargetsCopy.Create(AppContext.BaseDirectory, tempRoot);
            // Re-verify the per-run copy so a swap between the check above and the copy itself is also refused.
            if (await ReportToolTargetsProblemAsync(Path.GetDirectoryName(runTargets.TargetsPath)!, Console.Error).ConfigureAwait(false))
            {
                return 2;
            }
            int exitCode = await DispatchAsync(mutationSummaryMarkdown, affected, entry.TargetFullPath, tempRoot, runTargets.TargetsPath, outputFullPath,
                entry.RepositoryRoot, selfPolicy, baseRefOverride, entry.WorkingDirectory, spelledTempDirectory, cancellationToken).ConfigureAwait(false);
            return await ApplyTrustCheckAsync(exitCode, runTargets.Verify(), Console.Error).ConfigureAwait(false);
        }
        finally
        {
            RunTargetsCopy.DeleteRunRoot(tempRoot);
        }
    }

    internal static async Task<int> ApplyTrustCheckAsync(int exitCode, string? trustMessage, TextWriter error)
    {
        if (trustMessage is null)
        {
            return exitCode;
        }
        await error.WriteLineAsync($"SY-TRUST: {trustMessage}", CancellationToken.None).ConfigureAwait(false);
        await error.WriteLineAsync("sy11a-lint: could not check", CancellationToken.None).ConfigureAwait(false);
        return 2;
    }

    private static async Task<bool> ReportToolTargetsProblemAsync(string directory, TextWriter error)
    {
        ToolProblem? problem = ToolTargetsManifest.VerifyEmbedded(directory, "sy11a-lint.targets");
        if (problem is null
            && File.Exists(Path.Combine(directory, "sy11a.inject.targets")))
        {
            problem = ToolTargetsManifest.VerifyEmbedded(directory, "sy11a.inject.targets");
        }

        if (problem is null)
        {
            return false;
        }

        await error.WriteLineAsync($"{problem.Id}: {problem.Message}", CancellationToken.None).ConfigureAwait(false);
        await error.WriteLineAsync("sy11a-lint: could not check", CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    private static async Task<int> DispatchAsync(
        string mutationSummaryMarkdown, bool affected, string targetFullPath, string tempRoot, string targetsPath,
        string outputFullPath, string repositoryRoot, bool selfPolicy,
        string? baseRefOverride,
        string buildWorkingDirectory,
        string spelledTempDirectory,
        CancellationToken cancellationToken)
    {
        // #1391: every child this run starts gets the resolved TMPDIR the
        // temp root was created under, never the spelling.
        using IDisposable childTempDirectory = GateEnvironment.UseRunTempDirectory(Path.GetDirectoryName(tempRoot) ?? tempRoot);

        // Per M4 review 3 finding 5: resolve the trust roots early (and the trusted
        // dotnet path) so every child invocation uses the trusted binary with the
        // allowlisted environment. A SY-TRUST failure short-circuits both branches.
        TrackedFiles trackedFilesForTrust = await TrackedFiles.LoadAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        TrustRoots trust;
        string dotnetPath;
        try
        {
            trust = await PhaseTiming.TimeAsync(
                "probes",
                async () => await TrustRoots.ResolveAsync(buildWorkingDirectory, repositoryRoot, tempRoot, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            // #1379: the restore's placement refusal compares the TMPDIR
            // spelling read once above, not a second read of the environment.
            trust.RunTempDirectorySpelling = spelledTempDirectory;
            dotnetPath = TrustRoots.ResolveTrustedDotnetPath(trust.NetCoreRoot);
        }
        catch (TrustFailureException ex)
        {
            CheckRunInfo trustRunInfo = new(
                affected ? "affected" : "full",
                BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null);
            return WriteTrustFailureReport(mutationSummaryMarkdown, ex, outputFullPath, repositoryRoot,
                trustRunInfo, trackedFilesForTrust, selfPolicy);
        }

        if (affected)
        {
            return await RunAffectedAsync(mutationSummaryMarkdown, targetFullPath, tempRoot, targetsPath, outputFullPath,
                repositoryRoot, selfPolicy, baseRefOverride, buildWorkingDirectory, dotnetPath, trust, trackedFilesForTrust, cancellationToken).ConfigureAwait(false);
        }
        return await RunFullAsync(mutationSummaryMarkdown, targetFullPath, tempRoot, targetsPath, outputFullPath,
            repositoryRoot, selfPolicy, buildWorkingDirectory, dotnetPath, trust, trackedFilesForTrust, cancellationToken).ConfigureAwait(false);
    }

    // #1379: the run's temp root is created under the RESOLVED TMPDIR, so
    // the host never reads its own run tree through a link that a sandbox
    // could repoint; a TMPDIR that cannot be resolved, or is spelled with
    // `.`/`..`, is refused with SY-SANDBOX (null) before anything is created.
    private static async Task<string?> CreateRunTempRootAsync(string spelledTempDirectory)
    {
        if (RunTempRootPlacement.TempDirectoryForRun(spelledTempDirectory, out string tempDirectory) is { } refusal)
        {
            await Console.Error.WriteLineAsync($"SY-SANDBOX: {refusal}", CancellationToken.None).ConfigureAwait(false);
            await Console.Error.WriteLineAsync("sy11a-lint: could not check", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        return CreateTempRoot(tempDirectory);
    }

    // The run's own tree, private by construction (the gate's user alone, like
    // the profile mode's temp root): the gate's private roots stand under it
    // when the home cannot give one, and the chain of such a root stops there.
    // The directory is the resolved TMPDIR (RunTempRootPlacement
    // .ResolveTempDirectory, #1379), so the run tree is named by its real path.
    internal static string CreateTempRoot(string tempDirectory) => RunTempDirectory.CreateUnder(tempDirectory, "sy11a-lint-");

    private static async Task<int> RunFullAsync(
        string mutationSummaryMarkdown,
        string targetFullPath,
        string tempRoot,
        string targetsPath,
        string outputFullPath,
        string repositoryRoot,
        bool selfPolicy,
        string buildWorkingDirectory,
        string dotnetPath,
        TrustRoots trust,
        TrackedFiles trackedFiles,
        CancellationToken cancellationToken)
    {
        // Per M4 review 3 finding 1: in --full mode, also load the project graph and
        // check that every project in it produced a logger record (else
        // SY-NOTBUILT, mirroring --affected mode). The set is computed once and
        // passed through the build pipeline so the expected-vs-compiled
        // check runs on every build result (first build AND the retry after a
        // SY-BUILDLOG / SY-BUILD fail).
        // Per M4 fix 11: a project file (.csproj) without a resolved solution is its own
        // expected set (the project itself, plus whatever the graph reader pulls in via
        // ProjectReference). The graph is loaded with the same retry as --affected;
        // either failure path returns a SY-GRAPH tool problem that is written here and
        // the run exits 2. A successful load that yields zero projects is also a
        // SY-GRAPH tool problem: an empty graph means the consumer cannot answer
        // "did everything compile?" and the gate must fail closed. The full-mode
        // Run info stays "full".
        //
        // Per M4 fix 14 item 1: the loader returns the resolved graph target (the
        // single file MSBuild accepts) alongside the expected set, and that file is
        // the one we hand to the build pipeline. The directory itself never
        // reaches `dotnet build`, so the graph and the build always use the same
        // entry file.
        ExpectedProjects loaded = await CheckPipeline.LoadExpectedProjectsAsync(
            GraphRequest(targetFullPath, "full", tempRoot, targetsPath, repositoryRoot, selfPolicy, buildWorkingDirectory, dotnetPath, trust, trackedFiles),
            cancellationToken).ConfigureAwait(false);
        if (loaded.Failure is { } loadFailure)
        {
            return LintReportFile.WriteAndReport(mutationSummaryMarkdown, loadFailure, outputFullPath, repositoryRoot);
        }

        CheckReport report = await CheckPipeline.BuildAndReportAsync(
            new BuildRequest(
                loaded.GraphTarget!,
                tempRoot,
                targetsPath,
                repositoryRoot,
                Workspace: null,
                new CheckRunInfo("full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null),
                SelectedProjects: null,
                selfPolicy,
                buildWorkingDirectory,
                dotnetPath,
                trust,
                trackedFiles,
                ExpectedProjectsForFull: loaded.Expected,
                Policy: null,
                // SY-LAYOUT: the layout root and the direct dependents come from the
                // graph read above - the very same read, so no second graph load.
                // Per #738: a .slnf target is measured from its parent solution.
                LayoutRoot: LayoutInputs.RootOf(SelectionFile.LayoutTargetOf(loaded.GraphTarget!), repositoryRoot),
                ProjectDependents: loaded.Graph is { } fullGraph ? LayoutInputs.DependentsOf(fullGraph) : null),
            cancellationToken).ConfigureAwait(false);
        return LintReportFile.WriteAndReport(mutationSummaryMarkdown, report, outputFullPath, repositoryRoot);
    }

    private static async Task<int> RunAffectedAsync(
        string mutationSummaryMarkdown,
        string targetFullPath,
        string tempRoot,
        string targetsPath,
        string outputFullPath,
        string repositoryRoot,
        bool selfPolicy,
        string? baseRefOverride,
        string buildWorkingDirectory,
        string dotnetPath,
        TrustRoots trust,
        TrackedFiles trackedFiles,
        CancellationToken cancellationToken)
    {
        // Per #281: --affected accepts the same targets as --full (a .sln /
        // .slnx / .slnf / *proj file, or a directory with exactly one of those)
        // and goes through the same resolver. A target the resolver cannot
        // accept becomes a SY-GRAPH report in affected mode; the run exits
        // with whatever the report gives. A project target's graph is its
        // ProjectReference closure, and a change outside that closure is
        // already handled by the shared AffectedSelector (#211 — counts
        // nowhere, no note), the same as a change outside the solution.
        (string? graphTarget, CheckReport? graphFailure) = CheckPipeline.ResolveGraphTarget("affected", targetFullPath, repositoryRoot, selfPolicy);
        if (graphTarget is null)
        {
            return LintReportFile.WriteAndReport(mutationSummaryMarkdown, graphFailure!, outputFullPath, repositoryRoot);
        }

        (ChangeSet? changeSet, int changeSetExit) = await GetAffectedChangeSetAsync(
            mutationSummaryMarkdown, outputFullPath, repositoryRoot, selfPolicy, baseRefOverride, cancellationToken).ConfigureAwait(false);
        if (changeSet is null)
        {
            return changeSetExit;
        }

        (ProjectGraph graph, int earlyExit) = await LoadAffectedGraphAsync(
            mutationSummaryMarkdown, GraphRequest(graphTarget, "affected", tempRoot, targetsPath, repositoryRoot, selfPolicy, buildWorkingDirectory, dotnetPath, trust, trackedFiles),
            changeSet, outputFullPath, cancellationToken).ConfigureAwait(false);
        if (earlyExit is not 0)
        {
            return earlyExit;
        }

        AffectedSelection selection = AffectedSelector.Select(repositoryRoot, changeSet.ChangedFiles, graph);

        if (selection.Kind is AffectedKind.Nothing)
        {
            return WriteNothingAffectedReport(mutationSummaryMarkdown, changeSet, outputFullPath, repositoryRoot);
        }

        if (selection.Kind is AffectedKind.Full)
        {
            // Per M4 review 4 finding 2: when --affected falls back to a full build,
            // the expected-projects check still runs. The graph is the same one the
            // affected read produced; filter it the same way as --full does (csproj
            // only) and hand the set to the build pipeline. Without this,
            // a build with no record for a project that did not change silently
            // slips through on every full-fallback run.
            return await RunAffectedFullBuildAsync(
                mutationSummaryMarkdown, graphTarget, selection, changeSet, graph, tempRoot, targetsPath, outputFullPath,
                repositoryRoot, selfPolicy, buildWorkingDirectory, dotnetPath, trust,
                trackedFiles, cancellationToken).ConfigureAwait(false);
        }

        return await RunSelectedProjectsAsync(
            mutationSummaryMarkdown, selection, graphTarget, graph, changeSet, repositoryRoot, tempRoot, targetsPath,
            outputFullPath, selfPolicy, buildWorkingDirectory, dotnetPath, trust, trackedFiles, cancellationToken).ConfigureAwait(false);
    }

    // The change set of an affected run with exit 0 (go on), or a null
    // change set and the exit of the report written instead: the git
    // failure's SY-GIT report, or (#1368 C3) the nothing-affected report of
    // an empty change set (exit 0 too, so the null change set, not the exit,
    // says stop). The empty change set is Nothing for every graph, so its
    // report, the one the full path writes for a Nothing selection, is
    // written before the restore and the graph read. The trade-off is
    // accepted (EmptyChangeSet): a restore or graph read that would have
    // failed (exit 2) does not run, so such a run is exit 0. Any non-empty
    // change set goes the full way.
    private static async Task<(ChangeSet? ChangeSet, int Exit)> GetAffectedChangeSetAsync(
        string mutationSummaryMarkdown,
        string outputFullPath,
        string repositoryRoot,
        bool selfPolicy,
        string? baseRefOverride,
        CancellationToken cancellationToken)
    {
        ChangeSet changeSet;
        try
        {
            // #1372: the untracked output of an earlier run under the lint's
            // own artifacts root is not a change.
            changeSet = await GitChanges.GetAsync(repositoryRoot, baseRefOverride, LintReportFile.ToolName, cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            return (null, WriteGitFailureReport(mutationSummaryMarkdown, ex, outputFullPath, repositoryRoot, selfPolicy));
        }

        if (EmptyChangeSet.Holds(changeSet))
        {
            return (null, EmptyChangeSet.Report(() => WriteNothingAffectedReport(mutationSummaryMarkdown, changeSet, outputFullPath, repositoryRoot)));
        }

        return (changeSet, 0);
    }

    private static async Task<int> RunAffectedFullBuildAsync(
        string mutationSummaryMarkdown,
        string graphTarget,
        AffectedSelection selection,
        ChangeSet changeSet,
        ProjectGraph graph,
        string tempRoot,
        string targetsPath,
        string outputFullPath,
        string repositoryRoot,
        bool selfPolicy,
        string buildWorkingDirectory,
        string dotnetPath,
        TrustRoots trust,
        TrackedFiles trackedFiles,
        CancellationToken cancellationToken)
    {
        // Per M4 review 5 finding 5: when --affected falls back to a full build,
        // the expected-projects set is built from graph.Projects ∩ *.csproj and
        // then extended through TryExtendExpectedByReferencesAsync (the same
        // reference-closure walk --full uses), so a record that lives on a
        // transitively-referenced project is still required for SY-NOTBUILT.
        // If the extension fails (an unrecoverable graph read), we exit 2 with
        // the same SY-GRAPH report path that --full uses.
        //
        // Per #281: when the user pointed at a project file, the full fallback
        // builds that project file (its ProjectReference closure was already
        // walked into the expected set above), not the whole solution.
        HashSet<string> expectedProjects = [with(StringComparer.Ordinal)];
        foreach (string project in graph.Projects)
        {
            if (CheckPipeline.IsCsprojPath(project))
            {
                expectedProjects.Add(CheckPipeline.NormalizePath(project));
            }
        }

        List<ProjectGraph> subgraphs = [];
        CheckReport? extendFailure = await CheckPipeline.TryExtendExpectedByReferencesAsync(
            graph, expectedProjects,
            GraphRequest(graphTarget, "full", tempRoot, targetsPath, repositoryRoot, selfPolicy, buildWorkingDirectory, dotnetPath, trust, trackedFiles),
            cancellationToken, subgraphs).ConfigureAwait(false);
        if (extendFailure is not null)
        {
            return LintReportFile.WriteAndReport(mutationSummaryMarkdown, extendFailure, outputFullPath, repositoryRoot);
        }

        CheckReport report = await CheckPipeline.BuildAndReportAsync(
            new BuildRequest(
                graphTarget,
                tempRoot,
                targetsPath,
                repositoryRoot,
                Workspace: null,
                new CheckRunInfo("full", changeSet.BaseRef, changeSet.BaseSha, changeSet.ChangedFiles, selection.FullReason, SelectedProjects: null, BuildSeconds: null),
                SelectedProjects: null,
                selfPolicy,
                buildWorkingDirectory,
                dotnetPath,
                trust,
                trackedFiles,
                ExpectedProjectsForFull: expectedProjects,
                Policy: null,
                // SY-LAYOUT: the same two inputs as --full, read from the graph this
                // path already loaded for the affected selection.
                // Per #738: a .slnf target is measured from its parent solution.
                LayoutRoot: LayoutInputs.RootOf(SelectionFile.LayoutTargetOf(graphTarget), repositoryRoot),
                ProjectDependents: LayoutInputs.DependentsOf(LayoutInputs.Merge(graph, subgraphs))),
            cancellationToken).ConfigureAwait(false);
        return LintReportFile.WriteAndReport(mutationSummaryMarkdown, report, outputFullPath, repositoryRoot);
    }

    private static int WriteGitFailureReport(string mutationSummaryMarkdown, AffectedException ex, string outputFullPath, string repositoryRoot, bool selfPolicy)
    {
        return WriteSingleProblemReport(mutationSummaryMarkdown, "SY-GIT", ex.Message,
            new CheckRunInfo("affected", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null),
            outputFullPath, repositoryRoot, selfPolicy);
    }

    // #1369: the project-graph read of a check run, planned from the same
    // roots the run's build request carries (the target, the per-run
    // targets copy, the repository, the working directory, the trusted
    // dotnet and the trust roots): CheckPipeline runs it inside the
    // restore's sandbox, never on the host.
    private static BuildRequest GraphRequest(
        string graphTarget, string mode, string tempRoot, string targetsPath, string repositoryRoot, bool selfPolicy,
        string buildWorkingDirectory, string dotnetPath, TrustRoots trust, TrackedFiles trackedFiles)
    {
        return new BuildRequest(
            graphTarget, tempRoot, targetsPath, repositoryRoot, Workspace: null,
            new CheckRunInfo(mode, BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null),
            SelectedProjects: null, selfPolicy, buildWorkingDirectory, dotnetPath, trust, trackedFiles,
            ExpectedProjectsForFull: null, Policy: null);
    }

    private static async Task<(ProjectGraph graph, int earlyExit)> LoadAffectedGraphAsync(
        string mutationSummaryMarkdown, BuildRequest graphRequest, ChangeSet changeSet, string outputFullPath,
        CancellationToken cancellationToken)
    {
        try
        {
            ProjectGraph graph = await CheckPipeline.LoadGraphWithRetryAsync(
                graphRequest, "graph", cancellationToken).ConfigureAwait(false);
            return (graph, 0);
        }
        catch (AffectedException ex2)
        {
            return WriteGraphFailureReport(mutationSummaryMarkdown, ex2, changeSet, outputFullPath, graphRequest.RepositoryRoot, graphRequest.SelfPolicy);
        }
    }

    private static (ProjectGraph graph, int earlyExit) WriteGraphFailureReport(string mutationSummaryMarkdown, AffectedException ex2, ChangeSet changeSet, string outputFullPath, string repositoryRoot, bool selfPolicy)
    {
        return (new ProjectGraph(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)),
            WriteSingleProblemReport(mutationSummaryMarkdown, ex2.RuleId, ex2.Message,
                new CheckRunInfo("affected", changeSet.BaseRef, changeSet.BaseSha, changeSet.ChangedFiles, FullReason: null, SelectedProjects: null, BuildSeconds: null, Sandbox: ex2.SandboxLine),
                outputFullPath, repositoryRoot, selfPolicy));
    }

    // The affected failure reports share one shape: a single tool problem on an
    // empty project set, the run facts the caller knows, written and exited on.
    // Only the rule id, the message, and the run facts differ.
    private static int WriteSingleProblemReport(string mutationSummaryMarkdown, string ruleId, string message,
        CheckRunInfo run, string outputFullPath, string repositoryRoot, bool selfPolicy)
    {
        List<ToolProblem> problems = [new ToolProblem(ruleId, message)];
        CheckReport report = ReportBuilder.Build(repositoryRoot, Array.Empty<CompiledProject>(), problems, selfPolicy: selfPolicy) with
        {
            Run = run,
        };
        return LintReportFile.WriteAndReport(mutationSummaryMarkdown, report, outputFullPath, repositoryRoot);
    }

    private static int WriteNothingAffectedReport(string mutationSummaryMarkdown, ChangeSet changeSet, string outputFullPath, string repositoryRoot)
    {
        CheckReport nothingReport = new(
            CheckStatus.NothingAffected,
            CheckExitCodes.For(CheckStatus.NothingAffected),
            Array.Empty<RuleInfo>(),
            Array.Empty<Finding>(),
            Array.Empty<ToolProblem>(),
            Array.Empty<string>(),
            Run: new CheckRunInfo(
                "affected",
                changeSet.BaseRef,
                changeSet.BaseSha,
                changeSet.ChangedFiles,
                FullReason: null,
                SelectedProjects: null,
                BuildSeconds: null));
        return LintReportFile.WriteAndReport(mutationSummaryMarkdown, nothingReport, outputFullPath, repositoryRoot);
    }

    private static async Task<int> RunSelectedProjectsAsync(
        string mutationSummaryMarkdown,
        AffectedSelection selection, string graphTarget, ProjectGraph graph, ChangeSet changeSet, string repositoryRoot,
        string tempRoot, string targetsPath, string outputFullPath,
        bool selfPolicy,
        string buildWorkingDirectory,
        string dotnetPath,
        TrustRoots trust,
        TrackedFiles trackedFiles,
        CancellationToken cancellationToken)
    {
        // Per #499: the selection is written into the repository itself, into
        // `<base>/artifacts/sy11a-lint/<run-id>`, so the build reads the
        // repository's own Directory.Solution.props / Directory.Solution.targets
        // / NuGet.config chain rather than some other tree in /tmp. Preparing it
        // is PrepareSelection's job, and it is the only step the AffectedException
        // below wraps; the build runs outside it, under the finally that deletes
        // the run directory on every path it was created on. graphTarget and
        // graph go on for the SY-LAYOUT inputs: they are read from the graph
        // this run resolved, never from the selection path the build opens.
        (string? RunDirectory, BuildRequest? Request, string? Refusal) prepared;
        try
        {
            prepared = PrepareSelection(selection, changeSet, graphTarget, graph, repositoryRoot, tempRoot, targetsPath, selfPolicy,
                buildWorkingDirectory, dotnetPath, trust, trackedFiles);
        }
        catch (AffectedException ex)
        {
            // Per #281: a `.slnf` target that we cannot read for its parent
            // solution (malformed JSON, missing solution.path) is a SY-GRAPH
            // tool problem in affected mode — the same shape the resolver
            // uses for an unresolvable target.
            CheckReport slnfReport = CheckPipeline.BuildGraphTargetFailureReport("affected", ex, repositoryRoot, selfPolicy);
            return LintReportFile.WriteAndReport(mutationSummaryMarkdown, slnfReport, outputFullPath, repositoryRoot);
        }

        try
        {
            // Per #499 (part 4, review): a refusal before the build - an unsafe
            // layout, a foreign chain file, a selection the gate cannot hash,
            // or an IO error while the run directory or the selection is
            // written - is a SY-WORKSPACE report, not an internal error.
            if (prepared.Refusal is { } refusal)
            {
                return WriteWorkspaceFailure(refusal, mutationSummaryMarkdown, outputFullPath, repositoryRoot, selfPolicy);
            }

            CheckReport report = await CheckPipeline.BuildAndReportAsync(prepared.Request!, cancellationToken).ConfigureAwait(false);
            return LintReportFile.WriteAndReport(mutationSummaryMarkdown, report, outputFullPath, repositoryRoot);
        }
        finally
        {
            // Per #499 (review): the path was computed before the run directory
            // was created, so a preparation that failed after the creation still
            // deletes what it created.
            if (prepared.RunDirectory is { } runDirectory)
            {
                SelectionRunDirectory.Delete(runDirectory);
            }
        }
    }

    // Per #499 (review): the whole selection preparation, and nothing else:
    // the refusals, the run directory, the selection file, the hash of the
    // bytes the gate just wrote and the BuildRequest built from all three
    // (graphTarget and graph ride along for that request's SY-LAYOUT inputs).
    // Hands back the request for the build, or a Refusal reason for the
    // SY-WORKSPACE report; RunDirectory is filled in on the refusal paths too
    // when the run directory had already been created, so the caller deletes
    // it either way. The workspace steps themselves (and the IO failure they
    // turn into that refusal) live in SelectionRunDirectory.Prepare:
    // CheckCommand sits at its SYA0103 coupling ceiling and may not name the
    // two IO exception types (case 0003 R-050, the same split
    // BannedSymbolsCopyCheck / PostRestoreClosureGate). Only the one .slnf
    // read at the top, which resolves the parent solution and so the base
    // directory, throws (AffectedException, the SY-GRAPH report the caller
    // writes); it runs before anything is created, so no run directory can
    // leak from it, and everything after it reports through the Refusal.
    private static (string? RunDirectory, BuildRequest? Request, string? Refusal) PrepareSelection(
        AffectedSelection selection,
        ChangeSet changeSet,
        string graphTarget,
        ProjectGraph graph,
        string repositoryRoot,
        string tempRoot,
        string targetsPath,
        bool selfPolicy,
        string buildWorkingDirectory,
        string dotnetPath,
        TrustRoots trust,
        TrackedFiles trackedFiles)
    {
        string parentSolution = SelectionFile.ParentSolutionOf(graphTarget);
        string baseDirectory = SelectionFile.BaseDirectoryOf(parentSolution);
        (string? runDirectory, string? selectionPath, string? selectionHash, string? refusal) =
            SelectionRunDirectory.Prepare(baseDirectory, repositoryRoot, graphTarget, parentSolution, selection.Projects);

        if (refusal is not null)
        {
            return (runDirectory, Request: null, Refusal: refusal);
        }

        // Per #499: a hash the gate could not compute refuses the run with a
        // SY-WORKSPACE report; a null SelectionHash would switch off both the
        // SY-TRUST re-check and the read-only bind.
        if (selectionHash is null)
        {
            return (runDirectory, Request: null, Refusal: $"{selectionPath} could not be read back after the gate wrote it");
        }

        BuildRequest request = AffectedBuildRequest(selectionPath!, selection, changeSet, parentSolution, graph, repositoryRoot,
            tempRoot, targetsPath, selfPolicy, buildWorkingDirectory, dotnetPath, trust, trackedFiles, selectionHash);
        return (runDirectory, request, Refusal: null);
    }

    // Per #499: the affected run's BuildRequest. Target is the selection file
    // the gate just wrote into the run directory, and selectionHash carries the
    // SHA-256 of those exact bytes so the build is checked against the file
    // this run wrote (PrepareSelection refuses the run with a
    // SY-WORKSPACE report when that hash could not be computed, so it is
    // non-null here). ExpectedProjectsForFull stays null (that set is --full's
    // SY-NOTBUILT input) and Policy stays null (profile mode sets both).
    // SY-LAYOUT: LayoutRoot and ProjectDependents come from parentSolution (the .slnf target's parent, resolved once) and
    // graph - the resolved graph target and the graph the selection was read
    // from - not from the selection path, which lives in a run directory
    // under artifacts/ and would measure the wrong root.
    private static BuildRequest AffectedBuildRequest(
        string selectionPath,
        AffectedSelection selection,
        ChangeSet changeSet,
        string parentSolution,
        ProjectGraph graph,
        string repositoryRoot,
        string tempRoot,
        string targetsPath,
        bool selfPolicy,
        string buildWorkingDirectory,
        string dotnetPath,
        TrustRoots trust,
        TrackedFiles trackedFiles,
        string selectionHash)
    {
        IReadOnlyList<RunProject> runProjects = CheckPipeline.BuildRunProjects(repositoryRoot, selection.Projects);
        // Per #499: the *proj target's selection is a .slnx, which MSBuild turns
        // into a solution metaproject that imports Directory.Solution.props /
        // Directory.Solution.targets from the run dir upward (repository root
        // and above); a --full build of the same project file has no solution
        // and imports none, so the .slnx build inherits files the --full build
        // never read. Disabling both imports pins it to the same chain the
        // solution-less *proj build sees. The .slnf kind needs nothing because
        // MSBuild takes the parent solution's directory for it (the selection
        // filter sits next to the solution it filters). null when the selection
        // is not a .slnx so the unaltered cases keep byte-identical invocations.
        IReadOnlyDictionary<string, string>? buildProperties = selectionPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ImportDirectorySolutionProps"] = "false",
                ["ImportDirectorySolutionTargets"] = "false",
            }
            : null;
        return new BuildRequest(
            selectionPath,
            tempRoot,
            targetsPath,
            repositoryRoot,
            Workspace: null,
            new CheckRunInfo("affected", changeSet.BaseRef, changeSet.BaseSha, changeSet.ChangedFiles, FullReason: null, runProjects, BuildSeconds: null),
            SelectedProjects: selection.Projects,
            selfPolicy,
            buildWorkingDirectory,
            dotnetPath,
            trust,
            trackedFiles,
            ExpectedProjectsForFull: null,
            Policy: null,
            BuildProperties: buildProperties,
            SelectionHash: selectionHash,
            // SY-LAYOUT: the same two inputs --full sets, read from the graph
            // this path already loaded for the affected selection.
            // Per #738: a .slnf target is measured from its parent solution.
            LayoutRoot: LayoutInputs.RootOf(parentSolution, repositoryRoot),
            ProjectDependents: LayoutInputs.DependentsOf(graph));
    }

    private static int WriteTrustFailureReport(string mutationSummaryMarkdown, TrustFailureException ex, string outputFullPath,
        string repositoryRoot, CheckRunInfo runInfoTemplate,
        TrackedFiles trackedFiles, bool selfPolicy)
    {
        List<ToolProblem> problems = [new ToolProblem("SY-TRUST", ex.Message)];
        if (trackedFiles.GitProblem is { } gitProblem)
        {
            problems.Add(gitProblem);
        }

        TrustRoots trust = new(packagesRoot: string.Empty, netCoreRoot: string.Empty, sdkVersion: null, repositoryRoot: repositoryRoot);
        CheckReport report = ReportBuilder.Build(repositoryRoot, Array.Empty<CompiledProject>(), problems,
            trackedFiles: trackedFiles, trust: trust, selfPolicy: selfPolicy) with
        {
            Run = runInfoTemplate,
        };
        return LintReportFile.WriteAndReport(mutationSummaryMarkdown, report, outputFullPath, repositoryRoot);
    }

    // Per #499: shared workspace-refusal helper for RunSelectedProjectsAsync.
    // Every refusal path (an unsafe layout or a foreign chain file before the
    // selection is written, an IO failure writing the run directory or the
    // selection, and a selection the gate just wrote but cannot hash) ends with
    // the same shape: build the SY-WORKSPACE report, write it, return its exit
    // code. Keeping the shape in one place keeps RunSelectedProjectsAsync
    // under MA0051.
    private static int WriteWorkspaceFailure(
        string reason,
        string mutationSummaryMarkdown,
        string outputFullPath,
        string repositoryRoot,
        bool selfPolicy)
    {
        CheckReport report = CheckPipeline.BuildWorkspaceFailureReport("affected", reason, repositoryRoot, selfPolicy);
        return LintReportFile.WriteAndReport(mutationSummaryMarkdown, report, outputFullPath, repositoryRoot);
    }
}
