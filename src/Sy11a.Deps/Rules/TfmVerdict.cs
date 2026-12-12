namespace Sy11a.Deps.Rules;

// The whole answer of the target-framework rules (case 0011
// R-062): the findings in the input order of the target frameworks,
// and the inputs not compared and why — a moniker the gate does not
// know, a channel the mirror does not carry. A record, because the
// verdict is data with value equality.
internal sealed record TfmVerdict(IReadOnlyList<TfmFinding> Findings, IReadOnlyList<string> NotChecked);
