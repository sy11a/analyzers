namespace Sy11a.Gate.Workspace;

// One variant family's row in the census (R-030, K2): the family id, the
// rule ids the family stands for, and one count per variant of the family
// (every variant of the counter is present, at 0 when absent). Family and
// variant ids only - the census file holds counts, rule ids and ids, no
// paths.
public sealed record CensusVariant(string Family, IReadOnlyList<string> RuleIds, IReadOnlyList<CensusVariantCount> Counts);