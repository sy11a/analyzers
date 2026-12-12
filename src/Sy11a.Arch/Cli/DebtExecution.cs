namespace Sy11a.Arch.Cli;

// What `debt` writes (the merged entry list) and what it reports
// (the report rows the operator reviews). Built once from the
// merge outcome and the `--add-new` flag.
internal sealed record DebtExecution(IReadOnlyList<MetricDebtDraftEntry> Entries, DebtReport Report);
