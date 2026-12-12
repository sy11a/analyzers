namespace Sy11a.Arch.Cli;

// One rule as the drafter intends it. `Debt` and `Reason` default to false /
// null so the existing call sites (the rule builder, the self-check tests)
// keep their positional shape; the drafter's cycle handling sets them when it
// records an internal cycle edge as a debt rule (case 0006 R-050a).
internal sealed record RuleSpec(string From, IReadOnlyList<string> To, bool Debt = false, string? Reason = null);
