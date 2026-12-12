namespace Sy11a.Arch.Cli;

// The result of merging the current measurement with the manifest's
// `metric_debt` (case 0004 R-067). One row per (project, symbol, metric)
// the merge decided to change, plus the manifest rows for projects the
// run did not measure. Rows are grouped in this order so the report
// reads top-to-bottom: `added` (only when the user passed --add-new),
// `would add` (the same symbols, the ones the run did not write), then
// `regressed` (the recorded value would have to go up to follow the
// code; the merge refuses to), `reduced` (the recorded value is
// tightened to the current one), `paid` (the metric is within the
// threshold or the symbol is gone, so the metric is removed from the
// entry), and `not measured` (the project the entry belongs to was not
// loaded; the entry is kept as-is). `Paid` covers both `DebtWithinThreshold`
// and `DebtSymbolGone`; the metric was paid, the row does not have to
// say how. `Paid (not applicable)` covers `DebtNotApplicable` separately
// because the operator reviewing the report may want to look at why a
// metric became inapplicable.
internal sealed class DebtReport
{
    public DebtReport(
        IReadOnlyList<DebtReportRow> added,
        IReadOnlyList<DebtReportRow> wouldAdd,
        IReadOnlyList<DebtReportRow> regressed,
        IReadOnlyList<DebtReportRow> reduced,
        IReadOnlyList<DebtReportRow> paid,
        IReadOnlyList<DebtReportRow> paidNotApplicable,
        IReadOnlyList<DebtReportRow> notMeasured)
    {
        Added = added;
        WouldAdd = wouldAdd;
        Regressed = regressed;
        Reduced = reduced;
        Paid = paid;
        PaidNotApplicable = paidNotApplicable;
        NotMeasured = notMeasured;
    }

    public IReadOnlyList<DebtReportRow> Added { get; }

    public IReadOnlyList<DebtReportRow> WouldAdd { get; }

    public IReadOnlyList<DebtReportRow> Regressed { get; }

    public IReadOnlyList<DebtReportRow> Reduced { get; }

    public IReadOnlyList<DebtReportRow> Paid { get; }

    public IReadOnlyList<DebtReportRow> PaidNotApplicable { get; }

    public IReadOnlyList<DebtReportRow> NotMeasured { get; }

    public bool HasOutstandingFailures
        => Regressed.Count > 0 || WouldAdd.Count > 0;
}
