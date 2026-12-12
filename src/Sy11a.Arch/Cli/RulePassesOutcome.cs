using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Either findings (success) or an error report (manifest problem / tool failure).
// The caller reads whichever is non-null and decides what to write.
// `Uses` is the collected cross-namespace edge list `UseCollector` builds
// over the loaded solution; it is needed by `ReportSectionsBuilder` for
// the diagram rendering.
internal sealed record RulePassesOutcome(IReadOnlyList<Finding>? Findings, UseCollection? Uses, CheckReport? ErrorReport, RulePassContext? Context)
{
    internal static RulePassesOutcome Success(IReadOnlyList<Finding> findings, UseCollection uses, RulePassContext context) => new(Findings: findings, Uses: uses, ErrorReport: null, Context: context);

    internal static RulePassesOutcome Failure(CheckReport report) => new(Findings: null, Uses: null, ErrorReport: report, Context: null);
}
