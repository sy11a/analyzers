namespace Sy11a.Arch.Cli;

// The output of the merge: the new `metric_debt` entry list and the
// report. The entries are ordinal-sorted by (project, symbol) and are
// ready for the YAML writer; the report is the list of changes the
// merge made, with the categories the report groups by. The merge
// itself fills the "would add", "regressed", "reduced", "paid",
// "paid (not applicable)" and "not measured" categories; the
// "added" category starts empty and the command copies "would add"
// into it when `--add-new` is in effect.
internal sealed record DebtMergeOutcome(
    IReadOnlyList<MetricDebtDraftEntry> Entries,
    DebtReport Report);
