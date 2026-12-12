namespace Sy11a.Arch.Cli;

// The six lists the merge fills. Each list is one report category.
// Kept as its own type so the merge and the execution builder can
// share the buckets without each method having to thread six
// parameters.
internal sealed class ReportBuckets
{
    public List<DebtReportRow> WouldAdd { get; } = [];

    public List<DebtReportRow> Regressed { get; } = [];

    public List<DebtReportRow> Reduced { get; } = [];

    public List<DebtReportRow> Paid { get; } = [];

    public List<DebtReportRow> PaidNotApplicable { get; } = [];

    public List<DebtReportRow> NotMeasured { get; } = [];
}
