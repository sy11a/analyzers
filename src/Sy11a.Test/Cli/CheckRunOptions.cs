namespace Sy11a.Test.Cli;

// The options `check` takes besides the shared ones (#1079): the tier
// filter (null: every tier runs), the no-build flag (the caller guarantees
// the tree is already built at this SHA, so the tool does not build it
// again) and the run settings of #1077 (the parallelism of the pool and the
// memory threshold the large tier waits on). One record, so the pipeline
// threads one value instead of two, and so the default run keeps the
// options it had.
// The vacuity gate (#1120, R-103): Vacuity turns the step on (valid only
// with --affected); VacuityTimeout is the minutes after which what is left
// of it becomes SYT-VACUITY-UNRUN notes (null: DefaultVacuityMinutes).
// MemoryThresholdOverride is the memory threshold the command line gave,
// in bytes (null: none was given). It is carried as the parser handed it
// over: an override that was given wins for every project, and a run
// without one lets every project wait on its own threshold.
internal sealed record CheckRunOptions(
    TestTierFilter? Tiers,
    bool NoBuild,
    int Parallel = TestParallelism.Default,
    bool Vacuity = false,
    int? VacuityTimeout = null,
    long? MemoryThresholdOverride = null)
{
    public const int DefaultVacuityMinutes = 10;

    // The options of a run without `--tiers`, without `--no-build` and
    // without `--parallel`: every tier runs, the tool builds the tree, and
    // one project runs at a time.
    public static readonly CheckRunOptions Default = new(Tiers: null, NoBuild: false);

    public TimeSpan VacuityBudget => TimeSpan.FromMinutes(VacuityTimeout ?? DefaultVacuityMinutes);
}
