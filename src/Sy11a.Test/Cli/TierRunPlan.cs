using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The run options of #1079, prepared once: the tier filter and the
// no-build flag, as the values every step of the run reads. `Running`
// are the projects of the selection that run (the filter applied),
// `Tiers` the filter itself (null: every tier runs), `NoBuild` the
// flag, `FilterExcludes` the one fact the run is partial on: did
// the filter leave a selected project out? `Parallel` and
// `MemoryThresholdBytes` are the run knobs of #1077 (how many projects
// run at once, and the free memory the large tier waits for): they are
// the values the command parsed, handed over to the runner as they
// are, so this command names no type of the pool.
// `MemoryThresholdOverride` is the override the command line gave (null:
// none was given): it wins for every project, and a project without one
// waits on its own threshold.
//
// One record, so the run-and-report step threads one prepared value and
// decides nothing about the filter itself: the coverage downgrade, the
// not-checked entries, the rules and the tier note all read the same
// prepared facts, so they cannot disagree about whether the run was
// partial.
internal sealed record TierRunPlan(
    List<TestProject> Running,
    TestTierFilter? Tiers,
    bool NoBuild,
    bool FilterExcludes,
    int Parallel,
    long MemoryThresholdBytes,
    long? MemoryThresholdOverride = null)
{
    // The plan of a run: the projects of the selection that run, and the
    // exclude fact every consumer reads. The fact is computed once, from
    // the same helper the tests reach (`FilterExcludesProjects`), so the
    // rules and the coverage downgrade cannot disagree about it.
    public static TierRunPlan Prepare(IReadOnlyList<TestProject> selection, CheckRunOptions options)
    {
        bool excludes = options.Tiers is { } filter && FilterExcludesProjects(filter, selection);

        // The memory threshold of the run: the override the command line
        // gave (null: none was given) and the threshold the guard itself
        // waits on (the override when there is one, the default
        // otherwise). The override is carried as the parser handed it
        // over: it wins for every project, whatever the projects own
        // thresholds say.
        long? overrideBytes = options.MemoryThresholdOverride;
        long guardBytes = overrideBytes ?? TestMemoryGuard.DefaultThresholdBytes;
        return new TierRunPlan(
            [.. RunningProjects(selection, options.Tiers)], options.Tiers, options.NoBuild, excludes,
            options.Parallel, guardBytes, overrideBytes);
    }

    // The notes of the run's memory thresholds: a value the clamp
    // changed is named (the project, the value the consumer gave and the
    // value the run used). The notes ride the report's advisory list;
    // they never fail the gate.
    public IReadOnlyList<AdvisorySignal> MemoryNotes()
    {
        List<AdvisorySignal> notes = [];
        foreach (TestProject project in Running)
        {
            if (project.MemoryThresholdGivenMegabytes is not { } given)
            {
                continue;
            }

            long used = project.MemoryThresholdBytes / TestMemoryGuard.BytesPerMegabyte;
            if (given == used)
            {
                continue;
            }

            notes.Add(new AdvisorySignal(
                Kind: "SYT-MEMORY",
                Path: project.RepoRelativePath,
                Line: 0,
                Message: string.Create(
                    CultureInfo.InvariantCulture,
                    $"the memory threshold of {project.Name} was clamped from {given} MB to {used} MB (the range is {TestMemoryGuard.MinimumThresholdMegabytes} MB to the total memory of the machine)"),
                Detail: null));
        }

        return notes;
    }

    // The tier note of a filtered run: empty when the filter left no
    // selected project out (a filter that excluded nothing skipped no
    // tier, so there is no skipped tier to name).
    public string TierSection(IReadOnlyList<TestProject> selection)
    {
        if (!FilterExcludes || Tiers is not { } filter)
        {
            return string.Empty;
        }

        return TierRunReport.Build(filter, selection);
    }

    // The test run of the plan (#1077), with the run's own cancellation
    // caught (#1245): the pool runs the running projects (up to `Parallel`
    // at once) and the outcomes are merged into the shared findings and
    // problems in the plan's order. The outcome is the result of the run:
    // the runs and the wall time of the run. It is returned, not kept: the
    // plan holds no state between the run and the report, so the wall time
    // reaches the report as a value. A run that was cancelled (a SIGTERM
    // during the run) has no outcome (null), so the caller writes the
    // report it has and exits with the SIGTERM code instead of letting the
    // cancellation escape as an internal error. The catch lives here and not in the command: the
    // plan owns the run, so it owns the run's answer to a cancellation -
    // and that answer is that the run has no outcome. The report the
    // caller writes is the report of the run so far: the scheduler keeps
    // the findings and the problems of the projects that finished and
    // names the cancellation as the run's own SYT-TIMEOUT.
    public async Task<TestRunOutcome?> RunCatchingCancellationAsync(
        string repositoryRoot,
        string dotnetPath,
        IReadOnlySet<string>? touchedTestKeys,
        List<Finding> findings,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
    {
        try
        {
            // The settings of the run (#1077): the parallelism of the pool and
            // the memory threshold the large tier waits on. The settings are
            // built here, from the values the plan holds, so the caller names
            // the values and not the settings type: the command parses the
            // options and hands the numbers over. The guard waits on the clock
            // it was built with, so the wait of the large tier and the rest of
            // the run measure themselves on one clock (#1245).
            TestRunSettings settings = new(
                Parallel,
                new TestMemoryGuard(MemoryThresholdBytes, TimeProvider.System),
                MemoryThresholdOverride);
            // The await sits inside the try on purpose: the catch has to
            // see the cancellation of the run. The run is the `tests` phase
            // (#1368 C8, a stderr line only).
            return await PhaseTiming.TimeAsync(
                "tests",
                async () => await TestRunner.RunOutcomeAsync(
                    Running, repositoryRoot, dotnetPath, touchedTestKeys,
                    findings, problems, settings, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    // The report-only sections of the run (pyramid, run rows with the wall
    // time of the run, slowest tests, small candidates). The outcome of the
    // run carries both the runs and the wall time of the run, so the report
    // is rendered from the outcome the run returned: the plan keeps no
    // state between the run and the report, and the wall time reaches the
    // report as a value.
    public static string ReportSections(
        TestRunOutcome outcome,
        string mode,
        CscEvidenceIndex evidence,
        string repositoryRoot,
        CancellationToken cancellationToken)
        => ReportSectionsBuilder.Build(outcome.Runs, mode, evidence, repositoryRoot, cancellationToken, outcome.WallTime);

    // The projects of the selection that run: every project when no tier
    // filter is on, the projects of the named tiers otherwise.
    internal static List<TestProject> RunningProjects(IReadOnlyList<TestProject> testProjects, TestTierFilter? tiers)
    {
        if (tiers is null)
        {
            return [.. testProjects];
        }

        return [.. testProjects.Where(project => tiers.Runs(project.Tier.Tier))];
    }

    // Did the tier filter leave a selected project out? The filter runs the
    // projects of the tiers it names, so fewer projects run than were
    // selected when the selection holds a project of a tier the filter does
    // not name (#1079). A filter that excluded nothing measured the whole
    // selection, so the rules that read the coverage stay enforced.
    internal static bool FilterExcludesProjects(TestTierFilter filter, IReadOnlyList<TestProject> selected)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(selected);

        return RunningProjects(selected, filter).Count < selected.Count;
    }
}
