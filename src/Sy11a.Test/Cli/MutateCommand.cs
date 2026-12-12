using System.Globalization;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Cli;

// Shared by `mutate --affected` and `mutate --full` (case 0002 M4, T42 / T45;
// R-090, R-093). The per-pair outcome record and the JSON output writer are
// shared; the `--affected` flow adds the affected-context preparation and
// per-pair pattern / hard-bound construction, the `--full` flow runs no
// change set (R-093). Both flows reach the same `RunSelectedAsync` tail and
// the same `EnumeratePairs` (test, production) order. The per-pair Stryker
// invocation, the pinned Stryker install and the pattern build live in
// `StrykerPairRun`, the production-project / changed-file mapping in
// `MutateTargets`; both are split off so this type stays under the SYA0103
// coupling limit (0003 R-050).
internal static class MutateCommand
{
    public static async Task<int> RunAffectedAsync(
        string targetFullPath,
        string tempRoot,
        string? output,
        string repositoryRoot,
        string? baseRefOverride,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        // The shared affected-context preparation (R-080, R-073):
        // graph-target resolve (#219), the targets-file check, git changes,
        // test-change analysis, restore, the project-graph read. The shared
        // helper returns the populated context or a typed failure.
        AffectedContextResult prepared = await CommonSteps.PrepareAffectedContextAsync(
            targetFullPath, tempRoot, repositoryRoot, baseRefOverride,
            buildWorkingDirectory, sandbox, dotnetPath, shortCircuitEmptyChangeSet: false, cancellationToken).ConfigureAwait(false);

        if (prepared.Failure is not null)
        {
            return await prepared.Failure.WriteStderrLineAndExitAsync().ConfigureAwait(false);
        }

        // Mutate never asks for the empty change set short-circuit (#1368
        // C3); an arm without a context is a tool error, never a clean run.
        if (prepared.IsEmptyChangeSet || prepared.Context is not { } context)
        {
            await Console.Error.WriteLineAsync(
                "sy11a-test: mutate --affected: no affected context (the empty change set short-circuit is check-only)",
                cancellationToken).ConfigureAwait(false);
            return 2;
        }

        string? headSha = await MutateInputs.ResolveHeadShaAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (headSha is null)
        {
            return 2;
        }

        IReadOnlyList<ManifestModule> manifestModules = MutateInputs.LoadManifestModules(repositoryRoot);

        return await RunFromContextAsync(
            context, tempRoot, output, repositoryRoot, headSha, manifestModules, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> RunFromContextAsync(
        AffectedContext context,
        string tempRoot,
        string? output,
        string repositoryRoot,
        string headSha,
        IReadOnlyList<ManifestModule> manifestModules,
        CancellationToken cancellationToken)
    {
        (AffectedSelection selection, IReadOnlyList<TestProjectFacts> facts, IReadOnlyDictionary<string, IReadOnlySet<string>> assemblyReferences) =
            SelectAndReadFacts(context, repositoryRoot, tempRoot);

        int? earlyExit = await TryRunEarlyExitAsync(selection, output, headSha, context.ChangeSet, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (earlyExit is not null)
        {
            return earlyExit.Value;
        }

        (List<TestProject> keptTestProjects, List<string> skippedLarge, int? toolFailure) =
            await SelectAndPreflightAsync(selection, facts, repositoryRoot, cancellationToken).ConfigureAwait(false);

        Dictionary<string, TestProjectFacts> factsByPath = MutateTargets.BuildFactsByPath(facts);
        Dictionary<string, string> productionDirectories = MutateTargets.ProductionProjectDirectories(factsByPath, repositoryRoot);

        return toolFailure ?? await RunSelectedAsync(
            output, keptTestProjects, skippedLarge, context.Graph, facts, repositoryRoot,
            tempRoot,
            assemblyReferences,
            context.TestChanges.ChangedLines,
            headSha, manifestModules,
            context.ChangeSet,
            PairRunPlan.Affected(
                BuildAffectedPairDelegate(
                    context, repositoryRoot, tempRoot, factsByPath,
                    MutateTargets.GroupChangedFilesByDeepestProductionProject(context.TestChanges.ChangedLines, productionDirectories),
                    productionDirectories)),
            shard: null,
            timeBudget: null,
            budgetStarted: null,
            cancellationToken).ConfigureAwait(false);
    }

    // The `--affected` per-pair closure factory (R-091). Returns the
    // `Func<...>` the shared tail invokes per (test, production) pair:
    // look up the changed files under the production project's
    // directory, build patterns from the head file, compute the
    // per-run hard bound, invoke Stryker. A pair with no changed
    // files under its production project, or no patterns after the
    // file read, returns null (the shared tail skips it without
    // invoking Stryker). A `MutateFileReadException` is a tool
    // failure (exit 2): a deleted or unreadable changed file cannot
    // produce `--mutate` patterns, so failing the pair rather than
    // silently dropping those lines is the only way for the gate to
    // surface the missing coverage (R-070).
    private static Func<TestProject, string, StrykerInstall, CancellationToken, Task<PairOutcome?>> BuildAffectedPairDelegate(
        AffectedContext context,
        string repositoryRoot,
        string tempRoot,
        Dictionary<string, TestProjectFacts> factsByPath,
        IReadOnlyDictionary<string, IReadOnlyList<string>> filesByProductionDirectory,
        Dictionary<string, string> productionDirectories)
    {
        return async (testProject, productionPath, install, token) =>
        {
            if (!filesByProductionDirectory.TryGetValue(productionDirectories[productionPath], out IReadOnlyList<string>? changedFiles))
            {
                return null;
            }

            StrykerPairRun.MutatePatterns built;
            try
            {
                built = StrykerPairRun.BuildPatternsForFiles(productionDirectories[productionPath], changedFiles, context.TestChanges.ChangedLines, repositoryRoot);
            }
            catch (MutateFileReadException ex)
            {
                // The catch reports a failure, so the line carries no token:
                // it must reach the operator even when the run was cancelled.
                await Console.Error.WriteLineAsync($"sy11a-test: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
                return PairOutcome.ToolFailure();
            }

            if (built.Patterns.Count is 0)
            {
                return null;
            }

            TimeSpan hardTimeout = ComputeHardBound(testProject, changedFiles, context.TestChanges.ChangedLines, built.WholeFileLineCounts);
            return await StrykerPairRun.RunAsync(
                testProject, productionPath,
                built.Patterns, hardTimeout,
                repositoryRoot, install.ExecutablePath, install.VersionDirectory,
                tempRoot, token,
                // #1541: the mutation build's dialect comes from the config's
                // `language-version`, resolved from the production project's
                // LangVersion fact.
                MutateTargets.ResolveLangVersion(productionPath, factsByPath)).ConfigureAwait(false);
        };
    }

    // The selector runs once: the orchestrator wants one selection
    // shared by the early-exit check and the test-project picker, and
    // `Select` is a deterministic pure function (R-091). The facts
    // file is read once too: every pair in the shared pair iteration
    // needs the same `TestProjectFacts` map. Running both once keeps
    // the run deterministic and avoids re-reading the facts file per
    // (test, production) pair. The asmref map is read in the same
    // pass so the pair filter has the data the per-test-project
    // assembly-reference check needs (#246); a missing run dir leaves
    // it empty and the filter falls back to all direct references,
    // as before #246.
    private static (AffectedSelection Selection, IReadOnlyList<TestProjectFacts> Facts, IReadOnlyDictionary<string, IReadOnlySet<string>> AssemblyReferences) SelectAndReadFacts(
        AffectedContext context,
        string repositoryRoot,
        string tempRoot)
    {
        AffectedSelection selection = AffectedSelector.Select(repositoryRoot, context.ChangeSet.ChangedFiles, context.Graph);
        string graphDir = CommonSteps.GraphDirectoryOf(tempRoot);
        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(graphDir);
        IReadOnlyDictionary<string, IReadOnlySet<string>> assemblyReferences = AsmRefReader.Read(graphDir);
        return (selection, facts, assemblyReferences);
    }

    // Splits the selected test projects by tier (R-090): small and
    // medium are kept for Stryker, large are listed as skipped.
    private static (List<TestProject> Kept, List<string> SkippedLarge) SplitByTier(IReadOnlyList<TestProject> testProjects)
    {
        List<TestProject> kept = [.. testProjects.Where(p => p.Tier.Tier is "small" or "medium")];
        List<string> skipped = [.. testProjects.Where(p => p.Tier.Tier is "large").Select(p => p.Name)];
        return (kept, skipped);
    }

    // The Nothing-affected early exit: the affected selector reports
    // no projects, the report is an empty `survivors` / `runs` /
    // `skippedLarge` payload, and the exit code is 0 (R-090).
    private static async Task<int?> TryRunEarlyExitAsync(
        AffectedSelection selection,
        string? output,
        string headSha,
        ChangeSet? changeSet,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        if (selection.Kind is not AffectedKind.Nothing)
        {
            return null;
        }

        return await MutationOutputWriter.WriteAllOutputAsync(
            output, headSha, changeSet?.BaseSha, changeSet?.BaseRef,
            [], new SurvivorCounts(0, 0, 0, 0), [], [], [],
            [], repositoryRoot, cancellationToken).ConfigureAwait(false);
    }

    // The shared selection + sandbox/Docker preflight (R-090, S-5).
    // Tool problems during selection are written to stderr and
    // returned as a 2; the preflight failure is a SYT-PREFLIGHT line
    // on stderr and a 2. A clean path returns the kept test projects,
    // the skipped-large names, and a null toolFailure. `--full` passes
    // `Kind = Full` so `CommonSteps.SelectAffectedTestProjects`
    // returns every test project in the facts.
    internal static async Task<(List<TestProject> Kept, List<string> SkippedLarge, int? ToolFailure)> SelectAndPreflightAsync(
        AffectedSelection selection,
        IReadOnlyList<TestProjectFacts> facts,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        List<ToolProblem> problems = [];
        AffectedTestSelection selected = CommonSteps.SelectAffectedTestProjects(
            facts,
            selection,
            repositoryRoot, problems);
        if (problems.Count > 0)
        {
            CommonSteps.ReportToolProblems(problems);
            return ([], [], 2);
        }

        (List<TestProject> keptTestProjects, List<string> skippedLarge) = SplitByTier(selected.TestProjects);

        string? preflightProblem = await CommonSteps.CheckSandboxAndDockerPreflightAsync(keptTestProjects, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (preflightProblem is not null)
        {
            await Console.Error.WriteLineAsync($"sy11a-test: SYT-PREFLIGHT: {preflightProblem}", cancellationToken).ConfigureAwait(false);
            return ([], [], 2);
        }

        return (keptTestProjects, skippedLarge, null);
    }

    // The shared (test, production) iteration (R-090, R-093, #246). Same
    // order for both flows: by tier rank (small, medium, large) then
    // by project path. The production filter is `productionProjects`
    // (`MutateTargets.ProductionProjectsOf` returns only non-test,
    // no-tier projects, so `DirectReferences` cannot surface a test
    // or test-support project here). The assembly-reference filter
    // (`assemblyReferencesByTestProject`) drops a pair whose
    // production project is not a real assembly reference of the
    // test project: every project in this repository carries the four
    // analyzer / build-order `ProjectReference`s in
    // `Directory.Build.props` with `ReferenceOutputAssembly="false"`,
    // so a test project used to be paired with the analyzers, the
    // suppressors, the test gate and the architecture assembly too.
    // The asmref list from `sy11a-test.targets` records only the
    // assembly references, so the iteration can keep the same order
    // and skip those phantom pairs. A test project with no entry in
    // the map (an older targets file that did not write `.asmref.txt`)
    // falls back to all direct references, as before #246: the
    // asmref list is a strict subset of `DirectReferences`, so
    // dropping the filter is the safe default.
    // Internal for its unit test (the test asserts the per-pair order, the `productionProjects` filter and the assembly-reference filter).
    internal static IEnumerable<(TestProject Test, string ProductionPath)> EnumeratePairs(
        IReadOnlyList<TestProject> keptTestProjects,
        ProjectGraph graph,
        IReadOnlySet<string> productionProjects,
        IReadOnlyDictionary<string, IReadOnlySet<string>> assemblyReferencesByTestProject)
    {
        foreach (TestProject testProject in keptTestProjects
            .OrderBy(p => TierLimits.Rank(p.Tier.Tier))
            .ThenBy(p => p.ProjectPath, StringComparer.Ordinal))
        {
            IReadOnlySet<string>? asmRefs = ResolveAsmRefs(assemblyReferencesByTestProject, testProject);
            foreach (string productionPath in graph.DirectReferences(testProject.ProjectPath))
            {
                if (!productionProjects.Contains(productionPath))
                {
                    continue;
                }

                if (asmRefs?.Contains(productionPath) is false)
                {
                    continue;
                }

                yield return (testProject, productionPath);
            }
        }
    }

    // The per-test-project asmref lookup: null when the test project
    // is not in the map (an older targets file), the set otherwise.
    private static IReadOnlySet<string>? ResolveAsmRefs(
        IReadOnlyDictionary<string, IReadOnlySet<string>> assemblyReferencesByTestProject,
        TestProject testProject) =>
        assemblyReferencesByTestProject.TryGetValue(PathHelper.NormalizeAbsolute(testProject.ProjectPath), out IReadOnlySet<string>? found) ? found : null;

    // The shared tail (R-090, R-093, #246, #569): empty-output when nothing
    // was kept, then the pinned Stryker install, then the shared pair
    // iteration (the work itself lives in `RunPairsAsync` below). A null
    // install means the Stryker setup failed: the run ends with exit 2.
    // `budgetStarted` is the session stamp of the caller's clock: the
    // `--full` flow takes it before the graph build, so the graph build
    // and the pinned Stryker install count against the session budget
    // and not only the pairs (`null` = the flow has no budget).
    internal static async Task<int> RunSelectedAsync(
        string? output,
        IReadOnlyList<TestProject> keptTestProjects,
        List<string> skippedLarge,
        ProjectGraph graph,
        IReadOnlyList<TestProjectFacts> facts,
        string repositoryRoot,
        string tempRoot,
        IReadOnlyDictionary<string, IReadOnlySet<string>> assemblyReferencesByTestProject,
        ChangedLines? changedLinesForSelection,
        string headSha,
        IReadOnlyList<ManifestModule> manifestModules,
        ChangeSet? changeSet,
        PairRunPlan pairRunPlan,
        MutateShard? shard,
        TimeSpan? timeBudget,
        long? budgetStarted,
        CancellationToken cancellationToken)
    {
        if (keptTestProjects.Count is 0)
        {
            return await MutationOutputWriter.WriteAllOutputAsync(
                output, headSha, changeSet?.BaseSha, changeSet?.BaseRef,
                [], new SurvivorCounts(0, 0, 0, 0), [], [], [],
                skippedLarge, repositoryRoot, cancellationToken).ConfigureAwait(false);
        }

        StrykerInstall? install = await StrykerPairRun.EnsureStrykerAsync(cancellationToken).ConfigureAwait(false);
        if (install is null)
        {
            return 2;
        }

        return await RunPairsAsync(
            install, output, keptTestProjects, skippedLarge, graph, facts,
            repositoryRoot, tempRoot, assemblyReferencesByTestProject,
            changedLinesForSelection, headSha, manifestModules, changeSet,
            pairRunPlan, shard, timeBudget, budgetStarted, cancellationToken).ConfigureAwait(false);
    }

    // The pair run of the shared tail (R-090, R-093, #246, #569): the shared
    // pair iteration through the caller-supplied per-pair plan (each flow
    // owns its patterns and hard bound), then the JSON output. A null
    // callback outcome means "no work for this pair" (the affected flow
    // skips a pair with no changed lines under the production project, or
    // with no patterns after reading the changed files).
    // `ToolFailure` ends the run with exit 2; a clean run exits 0.
    // The output writer needs the head SHA, the manifest modules, and
    // the change set (`--affected`'s `context.ChangeSet`, `null` for
    // `--full`, R-093: no change set); both flows resolve and forward
    // them so the same shape is written.
    // `assemblyReferencesByTestProject` is the per-test-project
    // assembly-reference set from `AsmRefReader`; a test project that
    // is not in the map falls back to all direct references, as
    // before #246. The pair list is materialised up front so a
    // SIGTERM after N of M pairs can include the total in the output
    // note. The pieces that turn the iteration outcome into the exit
    // code (`NotesOf` / `ExitCodeOf`) are split off so their unit test
    // can run without the Stryker install.
    // `--shard <i>/<n>` (`shard`, validated up front to be `--full`-only)
    // re-partitions the iteration list into the shard's `kept` subset and
    // prepends shard notes to the writer's notes; the unsharded call
    // passes `shard: null` and the output stays byte-identical.
    // `budgetStarted` is the session stamp of the caller's clock: the
    // `--full` flow takes it before the graph build, so the graph build
    // and the pinned Stryker install count against the session budget
    // and not only the pairs (`null` = the flow has no budget).
    private static async Task<int> RunPairsAsync(
        StrykerInstall install,
        string? output,
        IReadOnlyList<TestProject> keptTestProjects,
        List<string> skippedLarge,
        ProjectGraph graph,
        IReadOnlyList<TestProjectFacts> facts,
        string repositoryRoot,
        string tempRoot,
        IReadOnlyDictionary<string, IReadOnlySet<string>> assemblyReferencesByTestProject,
        ChangedLines? changedLinesForSelection,
        string headSha,
        IReadOnlyList<ManifestModule> manifestModules,
        ChangeSet? changeSet,
        PairRunPlan pairRunPlan,
        MutateShard? shard,
        TimeSpan? timeBudget,
        long? budgetStarted,
        CancellationToken cancellationToken)
    {
        Dictionary<string, TestProjectFacts> factsByPath = MutateTargets.BuildFactsByPath(facts);
        IReadOnlySet<string> productionProjects = MutateTargets.ProductionProjectsOf(factsByPath);
        Dictionary<string, string> productionDirectories = MutateTargets.ProductionProjectDirectories(factsByPath, repositoryRoot);

        List<(TestProject Test, string ProductionPath)> allPairs = [
            .. EnumeratePairs(keptTestProjects, graph, productionProjects, assemblyReferencesByTestProject),
        ];

        (List<(TestProject Test, string ProductionPath)> iterationPairs, IReadOnlyList<string>? shardNotes) =
            ApplyShard(allPairs, shard);

        PairIteration iteration = await IteratePairsAsync(iterationPairs, install, pairRunPlan, repositoryRoot, tempRoot, TimeProvider.System, timeBudget, budgetStarted, cancellationToken,
            // #1541: each pair's mutation build takes its dialect from the
            // config's `language-version`, resolved from the production
            // project's LangVersion fact.
            langVersionOf: productionPath => MutateTargets.ResolveLangVersion(productionPath, factsByPath)).ConfigureAwait(false);

        if (iteration.ToolFailure)
        {
            return 2;
        }

        IReadOnlyList<string>? notes = NotesOf(iteration, iterationPairs.Count);

        // `CancellationToken.None` is always passed: a SIGTERM mid-pair
        // cancels the caller's token, and one that lands after the last
        // pair (during the selection step or the write itself) must not
        // abort the JSON+Markdown write of the finished pairs (#246).
        // The write is bounded by `ProcessTerminationTimeout`, so the
        // file still lands on disk before the process is killed.
        int write = await MutationOutputWriter.WriteStrykerOutputAsync(
            output, iteration.Runs, iteration.Summaries,
            productionDirectories, facts, changedLinesForSelection,
            skippedLarge, headSha, manifestModules,
            changeSet?.BaseSha, changeSet?.BaseRef,
            repositoryRoot, CombineNotes(shardNotes, notes),
            CancellationToken.None).ConfigureAwait(false);
        return ExitCodeOf(iteration, write);
    }

    // The notes a finished `PairIteration` gives the writer (#246): the
    // `interrupted` note (a SIGTERM stopped the run mid-flight), the
    // `time budget` note (the session budget was spent, so the pairs
    // left were skipped) and the `time budget overrun` note (the pair
    // that ran past the expiry). `null` when the run needs no extra
    // note, so the writer's nullable parameter keeps its "no notes"
    // meaning.
    // Internal for its unit test (the test asserts the notes of an
    // interrupted run and of a budget-spent run).
    internal static IReadOnlyList<string>? NotesOf(PairIteration iteration, int totalPairs)
    {
        List<string> notes = [];
        if (iteration.Interrupted)
        {
            notes.Add(BuildInterruptedNote(iteration.FinishedPairs, totalPairs, iteration.LostTestProject, iteration.LostProductionPath, iteration.LostMidPair));
        }

        if (iteration.SkippedForBudget is { Count: > 0 })
        {
            notes.Add(BuildBudgetNote(iteration.FinishedPairs, totalPairs, iteration.SkippedForBudget));
        }

        // The overrun note: the session budget expired while a pair was
        // running, so that pair finished past the expiry. It is a note
        // of its own because the pair ran (it is not one of the skipped
        // pairs) and the report has to say that it went past the budget.
        if (iteration.OverrunForBudget is { } overrun)
        {
            notes.Add(BuildBudgetOverrunNote(overrun));
        }

        return notes.Count is 0 ? null : notes;
    }

    // The exit code of a finished `PairIteration` (#246): an interrupted
    // run exits 143 when the write succeeded and 2 when the write
    // failed; every other run exits with the write's result.
    // Internal for its unit test (the test asserts the exit code for
    // every combination of `Interrupted` / write result).
    internal static int ExitCodeOf(PairIteration iteration, int writeResult)
    {
        if (!iteration.Interrupted)
        {
            return writeResult;
        }

        return writeResult is 0 ? 143 : 2;
    }

    // The shard step split off `RunSelectedAsync` so the shared tail
    // stays under MA0051 (#569). `null` `shard` returns the full
    // `allPairs` list and no notes (the unsharded path is unchanged,
    // so the output stays byte-identical to today). A non-null `shard`
    // partitions the list into the shard's `kept` subset (in input
    // order; the iteration's order does not change) and the other
    // shards' `skipped` subset, then builds the shard notes that the
    // writer prepends to its own notes. `kept` is returned as a new
    // `List<>` so the iterator's `iterationPairs.Count` reflects the
    // shard's size (the SIGTERM note and the `totalPairs` count both
    // see the shard, not the full solution).
    // Internal for its unit test (MutateShardWiringTests: no shard keeps every pair and adds no notes).
    internal static (List<(TestProject Test, string ProductionPath)> Kept, IReadOnlyList<string>? Notes) ApplyShard(
        IReadOnlyList<(TestProject Test, string ProductionPath)> allPairs,
        MutateShard? shard)
    {
        if (shard is null)
        {
            return ([.. allPairs], null);
        }

        // `--shard <i>/<n>` (#569): the pair list is partitioned into
        // the shard's `kept` subset and the other shards'
        // `skipped` subset (both in input order); the iteration, the
        // `totalPairs` count and the shard notes all switch to the
        // `kept` subset so a SIGTERM note and the report see the
        // shard's size and the report knows it is a shard. `null`
        // `shard` keeps the pair list, the count and the notes
        // unchanged (the unsharded output is byte-identical to today).
        (List<(TestProject Test, string ProductionPath)> kept, List<(TestProject Test, string ProductionPath)> skipped) = shard.Split(allPairs);
        return (kept, shard.Notes(kept, skipped));
    }

    // The shard + interrupted-note merge (#569). The unsharded call
    // passes a `null` `shardNotes` and the writer sees the same value
    // it sees today (byte-identical output). A sharded call with no
    // SIGTERM sees only the shard notes; one with a SIGTERM sees the
    // shard notes followed by the interrupted note. The combined list
    // collapses to `null` when both inputs are "empty" (a `null`
    // `shardNotes` and a `null` `notes` from `NotesOf`) so the
    // writer's nullable parameter is honoured uniformly.
    // Internal for its unit test (MutateShardWiringTests: without shard notes the finish notes pass through unchanged).
    internal static IReadOnlyList<string>? CombineNotes(
        IReadOnlyList<string>? shardNotes,
        IReadOnlyList<string>? notes)
    {
        if (shardNotes is null)
        {
            return notes;
        }

        if (notes is null)
        {
            return shardNotes;
        }

        return [.. shardNotes, .. notes];
    }

    // The per-pair iteration split off from `RunSelectedAsync` to keep it
    // under the SYA0103 method-length cap (0003 R-050). The same
    // behaviour: the caller's per-pair plan runs for every pair
    // unless a cancellation token fires (an `OperationCanceledException`
    // from the pair run during a pair, or the token is cancelled
    // between pairs). A `ToolFailure` outcome ends the iteration; a
    // null outcome means "no work for this pair" (the affected flow
    // skips a pair with no changed lines under the production
    // project, or with no patterns after reading the changed files).
    // An `OperationCanceledException` is treated as an interruption
    // only when `cancellationToken` is cancelled — a Stryker OCE
    // raised on a different token is not our signal and propagates.
    // A `ToolFailure` that races the signal (see
    // `RunOnePairStepAsync`) is also treated as an interruption;
    // the pair is lost. `FinishedPairs` counts the
    // pairs the loop got through (including pairs whose outcome
    // was null), so the interrupted note reports N pairs, not
    // `Runs.Count`.
    // `timeProvider` is the clock the 2 s "wait for the token to catch
    // up" delay in `RunOnePairStepAsync` runs against (#246). The
    // production path passes `TimeProvider.System`; small-tier tests
    // pass a fake so the run does not stall on the real clock.
    // The same iteration under a session time budget (`mutate --full
    // --time-budget`): a pair starts only while the budget measured on
    // `timeProvider` from the session stamp is not spent. The pairs left when
    // the budget runs out are not run and not failed: they are counted in
    // `SkippedForBudget`, the output names them in a note, and the JSON is
    // still written. A pair that already runs is not cut short: it finishes
    // past the expiry and is named in the overrun note. The overrun is named
    // once, after the pairs are done: the budget gates the pair starts
    // only, so the last pair that ran is the one that crossed the expiry,
    // and at most one pair can overrun (the budget only ever grows).
    // `budgetStarted` is the session stamp of the same clock: the `--full`
    // flow takes it before the graph build, so the graph build and the
    // pinned Stryker install count against the budget and not only the
    // pairs. `null` means "no stamp": the iteration stamps its own clock,
    // so a run without a budget behaves as before.
    // Internal for its unit test (the test drives the budget with a fake clock).
    internal static async Task<PairIteration> IteratePairsAsync(
        IReadOnlyList<(TestProject Test, string ProductionPath)> allPairs,
        StrykerInstall install,
        PairRunPlan pairRunPlan,
        string repositoryRoot,
        string tempRoot,
        TimeProvider timeProvider,
        TimeSpan? timeBudget,
        long? budgetStarted,
        CancellationToken cancellationToken,
        Func<string, string>? langVersionOf = null)
    {
        long started = budgetStarted ?? timeProvider.GetTimestamp();
        List<string>? skippedForBudget = null;
        List<MutationRunSummary> summaries = [];
        List<MutationRunResult> runs = [];
        TestProject? lostTestProject = null;
        string? lostProductionPath = null;
        bool lostMidPair = false;
        bool interrupted = false;
        bool toolFailure = false;
        int finishedPairs = 0;

        for (int index = 0; index < allPairs.Count; index++)
        {
            (TestProject testProject, string productionPath) = allPairs[index];
            if (cancellationToken.IsCancellationRequested)
            {
                interrupted = true;
                break;
            }

            if (BudgetSpent(timeBudget, started, timeProvider))
            {
                skippedForBudget = [.. allPairs.Skip(index).Select(pair => $"{pair.Test.Name} x {Path.GetFileName(pair.ProductionPath)}")];
                break;
            }

            (PairStep step, MutationRunResult? result) = await RunOnePairStepAsync(
                testProject, productionPath, install, pairRunPlan, repositoryRoot, tempRoot, timeProvider, cancellationToken, langVersionOf).ConfigureAwait(false);
            if (step is PairStep.NullOutcome or PairStep.Appended)
            {
                finishedPairs = index + 1;
                if (step is PairStep.Appended)
                {
                    AppendRun(summaries, runs, result!);
                }
                continue;
            }
            if (step is PairStep.Interrupted)
            {
                lostTestProject = testProject;
                lostProductionPath = productionPath;
                lostMidPair = true;
                interrupted = true;
            }
            else
            {
                toolFailure = true;
            }
            break;
        }

        if (!interrupted && !toolFailure && skippedForBudget is null)
        {
            finishedPairs = allPairs.Count;
        }

        string? overrunForBudget = OverrunPair(timeBudget, started, timeProvider, allPairs, finishedPairs, interrupted, toolFailure);
        return new PairIteration(runs, summaries, lostTestProject, lostProductionPath, lostMidPair, interrupted, toolFailure, finishedPairs, skippedForBudget, overrunForBudget);
    }

    // The session budget check: is the budget spent at the moment the
    // clock says? The budget is measured from the session stamp, so the
    // graph build and the pinned Stryker install count against it too.
    // No budget means no check.
    private static bool BudgetSpent(TimeSpan? timeBudget, long started, TimeProvider timeProvider)
        => timeBudget is { } budget && timeProvider.GetElapsedTime(started) >= budget;

    // The pair that ran past the session budget's expiry, named the way
    // the notes name a pair (`<test> x <production file>`), or null when no
    // pair overran. The budget gates pair starts only, so a pair that is
    // already running is not cut short: it finishes past the expiry and the
    // next start sees the spent budget and skips the pairs left (R-093). At
    // most one pair can overrun, because the budget only ever grows - so
    // the overrun is the last pair that ran, and the iteration names it
    // once, after the pairs are done. A run that was interrupted or that
    // hit a tool failure names no overrun pair, and a budget spent before
    // the first pair names none either (no pair ran).
    private static string? OverrunPair(
        TimeSpan? timeBudget,
        long started,
        TimeProvider timeProvider,
        IReadOnlyList<(TestProject Test, string ProductionPath)> allPairs,
        int finishedPairs,
        bool interrupted,
        bool toolFailure)
    {
        if (interrupted || toolFailure || finishedPairs <= 0 || !BudgetSpent(timeBudget, started, timeProvider))
        {
            return null;
        }

        (TestProject testProject, string productionPath) = allPairs[finishedPairs - 1];
        return $"{testProject.Name} x {Path.GetFileName(productionPath)}";
    }

    // The outcome of one (test, production) pair invocation:
    //   `NullOutcome`  - the callback returned null (no work for this pair);
    //                   the loop increments `finishedPairs` and continues.
    //   `Appended`     - the callback returned a `Run` outcome; the loop
    //                   appends the result and increments `finishedPairs`.
    //   `Interrupted`  - the cancellation token fired (either an
    //                   `OperationCanceledException` from the pair run
    //                   whose token is our token, or a `ToolFailure`
    //                   outcome that races the signal — Stryker gets
    //                   the cgroup TERM directly and can come back as
    //                   a failure before .NET's signal thread cancels
    //                   our token, #246; the pair below waits up to
    //                   2 s for the token to catch up); the pair is
    //                   lost, the loop breaks.
    //   `ToolFailure`  - a tool problem (Stryker crashed, a non-zero
    //                   exit, a missing or malformed report) without the
    //                   token being cancelled; the loop breaks with
    //                   exit 2.
    // The pair run itself has two flavours: the affected plan's
    // delegate (the per-pair patterns and hard bound it builds) and the
    // full plan's direct `StrykerPairRun.RunAsync` call. A
    // `ToolFailure` outcome that races the signal waits up to 2 s for
    // the token to catch up before it is treated as a tool failure
    // (#246); the delay is driven by the caller-supplied `timeProvider`
    // so small-tier tests can drive a fake clock and finish in
    // milliseconds instead of blocking the runner on the real wall
    // clock.
    private static async Task<(PairStep Step, MutationRunResult? Result)> RunOnePairStepAsync(
        TestProject testProject,
        string productionPath,
        StrykerInstall install,
        PairRunPlan pairRunPlan,
        string repositoryRoot,
        string tempRoot,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        Func<string, string>? langVersionOf = null)
    {
        PairOutcome? maybeOutcome;
        try
        {
            if (pairRunPlan.AffectedDelegate is { } affected)
            {
                maybeOutcome = await affected(testProject, productionPath, install, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // R-093: no `--mutate` patterns, no per-run hard bound
                // (the timer job's timeout bounds the run).
                maybeOutcome = await StrykerPairRun.RunAsync(
                    testProject, productionPath, [], hardTimeout: null,
                    repositoryRoot, install.ExecutablePath, install.VersionDirectory,
                    tempRoot, cancellationToken,
                    // #1541: the mutation build's dialect comes from the
                    // config's `language-version`, resolved from the
                    // production project's LangVersion fact.
                    languageVersion: langVersionOf?.Invoke(productionPath)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (PairStep.Interrupted, null);
        }

        if (maybeOutcome is null)
        {
            return (PairStep.NullOutcome, null);
        }

        if (maybeOutcome.Kind is PairOutcomeKind.ToolFailure)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return (PairStep.Interrupted, null);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), timeProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return (PairStep.Interrupted, null);
            }

            return (PairStep.ToolFailure, null);
        }

        return (PairStep.Appended, maybeOutcome.Result);
    }

    private enum PairStep
    {
        NullOutcome,
        Appended,
        Interrupted,
        ToolFailure,
    }

    private static void AppendRun(
        List<MutationRunSummary> summaries,
        List<MutationRunResult> runs,
        MutationRunResult runResult)
    {
        MutationRunCounts.StatusCounts counts = MutationRunCounts.ByStatus(runResult.Mutants);
        double? score = MutationRunCounts.Score(counts.Killed, counts.Timeout, counts.Survived, counts.NoCoverage);
        summaries.Add(new MutationRunSummary(
            runResult.TestProject,
            runResult.ProductionProject,
            runResult.Tier,
            runResult.Mutants.Count,
            counts.Killed,
            counts.Survived,
            counts.NoCoverage,
            counts.Timeout,
            score));
        runs.Add(runResult);
    }

    // Internal for its unit test (the test pattern-matches the record's fields to assert the iteration outcome).
    internal sealed record PairIteration(
        List<MutationRunResult> Runs,
        List<MutationRunSummary> Summaries,
        TestProject? LostTestProject,
        string? LostProductionPath,
        bool LostMidPair,
        bool Interrupted,
        bool ToolFailure,
        int FinishedPairs,
        IReadOnlyList<string>? SkippedForBudget = null,
        string? OverrunForBudget = null);

    // The `time budget` note of the JSON's `notes` list: the session
    // budget was spent, so the pairs left were not run (they are skipped,
    // not failed, and the run still exits 0).
    // Internal for its unit test.
    internal static string BuildBudgetNote(int finishedCount, int totalPairs, IReadOnlyList<string> skippedPairs)
    {
        return string.Create(CultureInfo.InvariantCulture,
            $"time budget spent: {skippedPairs.Count} of {totalPairs} pairs were skipped after {finishedCount} finished: {string.Join(", ", skippedPairs)}");
    }

    // The `time budget overrun` note of the JSON's `notes` list: the
    // session budget expired while a pair was running, so that pair
    // finished past the expiry (the budget gates pair starts, a running
    // pair is not cut short). The pair is named the way the other notes
    // name it (`<test> x <production file>`).
    // Internal for its unit test.
    internal static string BuildBudgetOverrunNote(string overrunPair)
        => $"time budget overrun: the run of {overrunPair} finished after the session budget expired";

    // The `interrupted` note that goes into the JSON's `notes` list when
    // a SIGTERM (#246) stops the run mid-flight. Omit the trailing "the
    // run of <test> x <prod> was lost" clause when the cancellation
    // landed between pairs: nothing was running, so nothing was lost.
    // The test project is named by its `Name` (the file name without
    // extension); the production project is named by its file name so
    // the line stays one-liner-readable. The head carries `int`s so
    // `string.Create` with the invariant culture is the explicit
    // form; the lost-clause is all strings and a plain interpolation
    // is enough.
    // Internal for its unit test (the test asserts the head, the lost-clause omission between pairs and the lost-clause text).
    internal static string BuildInterruptedNote(
        int finishedCount,
        int totalPairs,
        TestProject? lostTestProject,
        string? lostProductionPath,
        bool lostMidPair)
    {
        string head = string.Create(CultureInfo.InvariantCulture,
            $"interrupted: stopped by a signal after {finishedCount} of {totalPairs} pairs");
        if (!lostMidPair || lostTestProject is null || lostProductionPath is null)
        {
            return head;
        }

        return $"{head}; the run of {lostTestProject.Name} x {Path.GetFileName(lostProductionPath)} was lost";
    }

    // Stryker inside the small-tier sandbox can fail to build because
    // its /tmp tmpfs hides the host's NuGet packages folder; surface it
    // only when the failing output names a path starting under the host's
    // /tmp, the folder the sandbox hides (#599: a mere `/tmp/` substring
    // also matches paths like `/home/u/.cache/ci/tmp/...` the sandbox
    // does not hide).
    internal static string? SandboxBuildHint(string tier, string runOutput, string testProjectName)
    {
        if (!string.Equals(tier, "small", StringComparison.Ordinal))
        {
            return null;
        }

        if (!runOutput.Contains("No project found", StringComparison.Ordinal)
            && !runOutput.Contains("simulated build failed", StringComparison.Ordinal))
        {
            return null;
        }

        if (!NamesAPathUnderTmp(runOutput))
        {
            return null;
        }

        return $"sy11a-test: Stryker could not build {testProjectName} inside the sandbox, which hides the host's /tmp. If the NuGet packages folder lies under /tmp through the repository's nuget.config, set NUGET_PACKAGES on the host or move the folder out of /tmp.";
    }

    // True when `/tmp/` appears in `output` at the start of the string or
    // immediately after a character that cannot be part of a path segment
    // name before it (whitespace, `'`, `"`, `(`, `[`, `=`, `:`, or `,`).
    // A free `/tmp/` substring inside another path - e.g. `/home/u/.cache/
    // ci/tmp/x` - is not a path under the host's /tmp and does not count
    // (#599).
    private static bool NamesAPathUnderTmp(string output)
    {
        int searchStart = 0;
        while (true)
        {
            int hit = output.IndexOf("/tmp/", searchStart, StringComparison.Ordinal);
            if (hit < 0)
            {
                return false;
            }

            if (hit is 0)
            {
                return true;
            }

            char preceding = output[hit - 1];
            if (preceding is ' ' or '\t' or '\n' or '\r'
                or '\'' or '"' or '(' or '[' or '=' or ':' or ',')
            {
                return true;
            }

            searchStart = hit + 1;
        }
    }

    // The per-run hang guard (R-090): a hang defence, not a budget, so
    // it is generous on purpose. The mutant count is unknown before the
    // run (it depends on Stryker's own analysis of the file), so the
    // changed line count stands in for it: a larger change carries more
    // potential mutants and is allowed proportionally more time, capped
    // so a runaway change cannot block the gate. Formula:
    //   bound = MutateHangGuardBase
    //         + testProject.Tier.Minutes * ChangedLineCount(files)
    // where ChangedLineCount is the sum of `EndLine - StartLine + 1`
    // over the file's ranges; a `WholeFile` change contributes the
    // file's actual line count, taken from the map
    // `StrykerPairRun.BuildPatternsForFiles` already produced while
    // reading the file for its patterns.
    // `ComputeHardBound` is pure: it does no I/O of its own. The cap
    // is `MutateHangGuardCap`; a tier with `Minutes == 0` (an unknown
    // tier) gets the base only.
    internal static TimeSpan ComputeHardBound(
        TestProject testProject,
        IReadOnlyList<string> changedFilesUnderProduction,
        ChangedLines changedLines,
        IReadOnlyDictionary<string, int> wholeFileLineCounts)
    {
        long changedLineCount = 0;
        foreach (string filePath in changedFilesUnderProduction)
        {
            ChangedFileLines fileLines = changedLines.Files[filePath];
            if (fileLines.WholeFile)
            {
                changedLineCount += wholeFileLineCounts[filePath];
            }
            else
            {
                foreach (ChangedLineRange range in fileLines.Ranges)
                {
                    changedLineCount += range.EndLine - range.StartLine + 1;
                }
            }
        }

        TimeSpan additional = TimeSpan.FromMinutes((double)testProject.Tier.Minutes * changedLineCount);
        TimeSpan bound = TestPolicy.MutateHangGuardBase + additional;
        return bound > TestPolicy.MutateHangGuardCap ? TestPolicy.MutateHangGuardCap : bound;
    }

    internal sealed record StrykerInstall(string ExecutablePath, string VersionDirectory);

    // The two flavours of the per-pair run (R-090, R-093): the
    // affected flow's delegate (it builds the per-pair patterns and the
    // per-run hard bound) and the full flow's direct
    // `StrykerPairRun.RunAsync` call (no patterns, no hard bound). The
    // full flavour runs in the iteration itself, so no async lambda with
    // a single await is needed.
    internal sealed record PairRunPlan(Func<TestProject, string, StrykerInstall, CancellationToken, Task<PairOutcome?>>? AffectedDelegate)
    {
        internal static PairRunPlan Full() => new(AffectedDelegate: null);

        internal static PairRunPlan Affected(Func<TestProject, string, StrykerInstall, CancellationToken, Task<PairOutcome?>> affectedDelegate) => new(affectedDelegate);
    }

    // The outcome of one (test, production) Stryker run:
    //   `Run`         - Stryker ran and the JSON report was read;
    //                   the result is the typed model.
    //   `ToolFailure` - a tool problem (Stryker crashed, a non-zero
    //                   exit, a missing or malformed report). The
    //                   error message is already on stderr; the caller
    //                   exits 2.
    internal sealed record PairOutcome(PairOutcomeKind Kind, MutationRunResult? Result)
    {
        public static PairOutcome Run(MutationRunResult result) => new(Kind: PairOutcomeKind.Run, Result: result);
        public static PairOutcome ToolFailure() => new(Kind: PairOutcomeKind.ToolFailure, Result: null);
    }

    internal enum PairOutcomeKind
    {
        Run,
        ToolFailure,
    }
}
