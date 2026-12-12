namespace Sy11a.Test;

// Policy values of sy11a-test: the tool's policy choices, ratcheted by policy
// change (R-083). The thresholds of R-080, R-081 and R-082 come from the
// 2026-10-13 corpus audit.
internal static class TestPolicy
{
    // Changed-lines coverage floor in percent (R-080). Policy value from the
    // 2026-10-13 corpus audit, ratcheted by policy change (R-083).
    public const int ChangedLinesCoverageFloor = 80;

    // The pyramid's policy targets (R-085): the section is report only.
    public const int PyramidTargetSmall = 70;
    public const int PyramidTargetMedium = 20;
    public const int PyramidTargetLarge = 10;

    // The slowest tests in the report (R-087).
    public const int SlowestTestsCount = 10;

    // The number of R-080, R-081 and R-082 findings per rule that the
    // report-only `check --full` section lists (#345): capped like the
    // slowest tests (R-087); a rule with none says `None.`, every
    // non-empty rule emits a `Showing N of M.` line that says how many
    // of the total it printed. The cap is a report width; the R-080 /
    // R-081 / R-082 thresholds themselves stay from the 2026-10-13
    // corpus audit (R-083) and are still errors in affected mode.
    // Policy value, ratcheted by policy change.
    public const int FullRuleReportCount = 10;

    // CRAP threshold on a changed method (R-081). Policy value from the
    // 2026-10-13 corpus audit, ratcheted by policy change (R-083).
    public const int CrapThreshold = 30;

    // Own cyclomatic complexity of a changed method that turns on the small-tier
    // rule (R-082). Policy value from the 2026-10-13 corpus audit, ratcheted by
    // policy change (R-083).
    public const int ComplexMethodThreshold = 10;

    // Small-tier branch coverage floor in percent for R-082. Policy value from
    // the 2026-10-13 corpus audit, ratcheted by policy change (R-083).
    public const int SmallBranchCoverageFloor = 50;

    // The Stryker pin for `sy11a-test mutate` (R-090, operator decision 2 of
    // 2026-10-12, M4). The tool runs at exactly this version, and the nupkg
    // is verified against the SHA-256 below before any `dotnet tool install`
    // is run; a version change is a policy change.
    public const string StrykerVersion = "5.0.0";

    // SHA-256 (lower-case hex) of `dotnet-stryker.5.0.0.nupkg` from nuget.org,
    // verified on 2026-10-13. A mismatch on the cached nupkg fails the
    // installer (T41); a version change is a policy change.
    public const string StrykerPackageSha256 = "bbc15ca7e765f850606b420721de20b5dcbbaa24aa7920f0ca9caebac79d86f5";

    // Fixed base of the per-run hang guard in `sy11a-test mutate` (R-090).
    // Stryker's build and its initial test run are non-mutation work; the
    // guard must cover them even on a pair with zero changed lines. Policy
    // value from the R-090 design the maintainer approved on 2026-10-13,
    // ratcheted by policy change (R-083).
    public static readonly TimeSpan MutateHangGuardBase = TimeSpan.FromMinutes(15);

    // Hard cap of the per-run hang guard in `sy11a-test mutate` (R-090).
    // The guard is a hang defence, not a budget, so the cap is generous on
    // purpose; `StrykerRunner` also enforces it as defence in depth on every
    // run. Policy value from the R-090 design the maintainer approved on
    // 2026-10-13, ratcheted by policy change (R-083).
    public static readonly TimeSpan MutateHangGuardCap = TimeSpan.FromHours(2);

    // The cap N of mutation survivors (R-091, M4). First value, ratcheted by
    // the corpus audit and nightly reports (R-083); the rule is advisory
    // (R-094) until R-091's floors turn on.
    public const int MutationSurvivorCap = 10;
}
