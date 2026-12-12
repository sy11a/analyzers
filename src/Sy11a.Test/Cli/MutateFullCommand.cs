using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// `sy11a-test mutate --full` (case 0002 M4, T45; R-090, R-093). `--full`
// has no change set, so it prepares the graph with
// `CommonSteps.PrepareFullGraphAsync`; every (kept test project,
// production project) pair then runs the whole production project
// (no `--mutate` patterns) with no per-run hard bound: only the
// timer job's timeout bounds the run (R-093). Both flows share the
// per-pair invocation, the install, the iteration order and the JSON
// output via `MutateCommand.RunSelectedAsync`; the survivor-selection
// step (`MutationSelectionStep.RunAsync`) is the same, with
// `changedLinesForSelection: null` so the step builds its own
// per-project whole-file scope from the sources it reads (R-093) —
// and the survivor selector's `noFastTest` still counts every
// uncovered mutant, because `SurvivorSelector.Select(runs,
// complexityAt, cap)` never sees the scope. `head` is the repository
// HEAD SHA (the same `MutateInputs` resolver `--affected` uses); `base`
// and `baseRef` are both `null` because there is no change set (R-093).
// `--time-budget` bounds the session: the clock starts before the
// graph build, no pair starts once the budget is spent, the pairs
// left are skipped and named in a note, and the JSON is still written.
// A pair that was already running is not cut short: it finishes past
// the expiry and is named in the overrun note.
internal static class MutateFullCommand
{
    public static async Task<int> RunAsync(
        string targetFullPath,
        string tempRoot,
        string? output,
        string repositoryRoot,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        MutateShard? shard,
        TimeSpan? timeBudget,
        CancellationToken cancellationToken)
    {
        // The session stamp of `--time-budget`: the budget bounds the
        // whole session, so the clock starts here, before the graph
        // build — the graph build and the pinned Stryker install count
        // against the budget and not only the pairs. The stamp comes
        // from `TimeProvider.System`, the clock the shared iteration
        // measures the budget on. No budget means no stamp.
        long? budgetStarted = timeBudget is null ? null : TimeProvider.System.GetTimestamp();

        (ProjectGraph? graph, AffectedContextFailure? failure) = await CommonSteps.PrepareFullGraphAsync(
            targetFullPath, tempRoot,
            buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return await failure.WriteStderrLineAndExitAsync().ConfigureAwait(false);
        }

        string? headSha = await MutateInputs.ResolveHeadShaAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (headSha is null)
        {
            return 2;
        }

        IReadOnlyList<ManifestModule> manifestModules = MutateInputs.LoadManifestModules(repositoryRoot);

        return await RunWithGraphAsync(graph!, tempRoot, output, repositoryRoot, headSha, manifestModules, shard, timeBudget, budgetStarted, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> RunWithGraphAsync(
        ProjectGraph graph,
        string tempRoot,
        string? output,
        string repositoryRoot,
        string headSha,
        IReadOnlyList<ManifestModule> manifestModules,
        MutateShard? shard,
        TimeSpan? timeBudget,
        long? budgetStarted,
        CancellationToken cancellationToken)
    {
        string graphDir = CommonSteps.GraphDirectoryOf(tempRoot);
        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(graphDir);
        IReadOnlyDictionary<string, IReadOnlySet<string>> assemblyReferences = AsmRefReader.Read(graphDir);
        AffectedSelection fullSelection = new(AffectedKind.Full, Array.Empty<SelectedProject>(), FullReason: null);

        (List<TestProject> keptTestProjects, List<string> skippedLarge, int? toolFailure) =
            await MutateCommand.SelectAndPreflightAsync(fullSelection, facts, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (toolFailure is not null)
        {
            return toolFailure.Value;
        }

        // `null` for `--full` (R-093): the selection step builds its
        // own per-project whole-file scope from the sources it
        // already reads. The step's existing `SourceReadException`
        // catch covers `--full` too (stderr line + exit 2). The
        // `changeSet` is `null` for `--full` (R-093: no change set);
        // the writer emits `head` only and leaves `base` / `baseRef`
        // null. `assemblyReferences` carries the per-test-project
        // asmref list (#246) so the shared pair iteration can drop
        // the analyzer / build-order references before iterating.
        // `shard` is `--full`-only (#569) and is forwarded to
        // `RunSelectedAsync`, which buckets the pair list before the
        // iteration and adds shard notes to the writer's notes.
        // The full flavour of the per-pair run is explicit: the shared
        // iteration calls `StrykerPairRun.RunAsync` itself (no
        // patterns, no per-run hard bound, R-093), so no async lambda
        // with a single await is needed here.
        return await MutateCommand.RunSelectedAsync(
            output, keptTestProjects, skippedLarge, graph, facts, repositoryRoot,
            tempRoot,
            assemblyReferences,
            changedLinesForSelection: null,
            headSha, manifestModules,
            changeSet: null,
            MutateCommand.PairRunPlan.Full(),
            shard,
            timeBudget,
            budgetStarted,
            cancellationToken).ConfigureAwait(false);
    }
}
