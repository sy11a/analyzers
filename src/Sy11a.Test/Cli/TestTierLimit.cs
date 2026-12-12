namespace Sy11a.Test.Cli;

internal sealed record TestTierLimit(string Tier, double Minutes, string MtpTimeout)
{
    // MTP cancels cooperatively at the tier limit; the tool gives it a 60 s grace
    // period before the hard stop kills the process tree (tests that ignore
    // cancellation, e.g. Thread.Sleep, are not stopped by MTP itself).
    public TimeSpan HardStopDelay => TimeSpan.FromMinutes(Minutes) + TimeSpan.FromSeconds(60);
}
