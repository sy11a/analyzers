namespace Sy11a.Gate.Verdicts;

// One failing item the profile verdict pass accepted (case 0006
// R-080): the original item (a finding, a finding-shaped projection,
// or any other T the caller passed in) and the operator verdict that
// covered it. The caller maps `Item` into its own accepted type and
// `Verdict.Reason` / `Verdict.Approved` into the user-visible text
// (`VerdictText.Approved`).
public sealed record AcceptedItem<T>(T Item, VerdictEntry Verdict);
