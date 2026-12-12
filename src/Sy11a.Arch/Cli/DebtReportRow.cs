namespace Sy11a.Arch.Cli;

// One line of the `debt` report. Project and symbol identify the
// entry, metric is the key (cyclomatic_complexity, ...), and the four
// int slots are the numeric payload the writer renders:
// `Value` is the current measurement the evaluator produced for this
// symbol and metric, `Threshold` is the threshold it produced or
// compared against, `Recorded` is the metric value that was already in
// the manifest before this run, and `New` is the metric value the
// merge chose to record (only set for `reduced`, where it differs
// from `Recorded`). The merge fills these as typed numbers; the
// writer decides the text. A row that fails the `init` rule on the
// documentation ID (see `MetricDebtBuilder.TryGetDocumentationId`)
// is not produced for the merge at all.
internal sealed record DebtReportRow(
    string Project,
    string Symbol,
    string Metric,
    int? Value,
    int? Threshold,
    int? Recorded,
    int? New);