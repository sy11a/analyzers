namespace Sy11a.Test.Cli;

// The run settings of #1077: how many projects run at once (Parallel) and
// the memory guard the large tier waits on (MemoryGuard). The guard
// carries the clock its wait runs against, so the settings carry no clock
// of their own: one guard lives on one clock, and the run cannot mix two
// of them (#1245). The default is the run without `--parallel`: one
// project at a time and the default guard on the system clock.
internal sealed record TestRunSettings(
    int Parallel,
    TestMemoryGuard MemoryGuard,
    long? MemoryThresholdOverride = null)
{
    public static readonly TestRunSettings Default = new(1, new TestMemoryGuard(TestMemoryGuard.DefaultThresholdBytes, TimeProvider.System));
}
