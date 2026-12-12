namespace Sy11a.Gate;

// `Reports`: for a rule of a counted family, the variants of that family whose sites the rule can report (#575
// item 3); null when the file does not say. `NoCounter`: for a rule that names a house variant but has no
// `variant` family, the recorded reason it has no variant counter (#503, D-11); null otherwise. `MinCSharp`: the
// lowest C# language version the rule applies to (#504, D-12); null when it has none.
public sealed record RuleKindEntry(
    string Id,
    RuleKind Kind,
    RuleEffect Effect,
    string? Variant,
    string Reason,
    IReadOnlyList<string>? Reports = null,
    string? NoCounter = null,
    decimal? MinCSharp = null);
