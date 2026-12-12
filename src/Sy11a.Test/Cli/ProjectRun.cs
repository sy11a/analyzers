namespace Sy11a.Test.Cli;

// One test project the runner actually ran. FirstRunTrxResults is the first
// run's TRX (never the retry's), parsed or an empty list when the TRX could
// not be read. FirstRunDuration is the wall time of that first run (not the
// retry, R-074) — the report's "Project runs" section divides it by the tier
// limit. The report-only sections (T26a, R-085 / R-087) read this from
// CheckCommand; the coverage code (T25a) still takes ResultsDirectory alone.
internal sealed record ProjectRun(
    string ResultsDirectory,
    string RepoRelativePath,
    string Tier,
    TimeSpan FirstRunDuration,
    IReadOnlyList<TrxTestResult> FirstRunTrxResults);
