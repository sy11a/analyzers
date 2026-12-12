using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.Cli.Profile;

// The verdict pass over the lint's profile report (case 0006 R-080 to
// R-082): the per-project compilations rebuilt from the Csc command
// lines (owned by `VerdictCompilations` in `Sy11a.Gate.Verdicts`), plus
// the verdict lookup results in file order. `Build` applies the verdicts
// to the failing findings (moving covered ones to the accepted list,
// surfacing the expired ones), and emits the report.
// ProfileReportBuilder.Build without `verdicts` does not change behaviour.
internal sealed record ProfileVerdictPass(
    VerdictCompilations Compilations,
    IReadOnlyList<VerdictCheckResult> Results);