using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// The verdict as the three lists the report carries (case 0011 R-060,
// R-004): the findings that gate, the advisory signals that do not, and
// the not-checked lines. A record, because the parts are data with
// value equality.
internal sealed record HostReportParts(
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<AdvisorySignal> Advisory,
    IReadOnlyList<NotCheckedRule> NotChecked);
