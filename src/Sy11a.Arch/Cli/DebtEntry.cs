namespace Sy11a.Arch.Cli;

// One row of the `--full` report's "Debt edges" table: every `debt: true`
// rule's `to` target. The table is ordinal-sorted by `From`, then `Target`.
internal sealed record DebtEntry(string From, string Target, string Reason, bool StillOccurs);
