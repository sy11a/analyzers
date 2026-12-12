namespace Sy11a.Gate.Variants;

/// <summary>
/// One variant family's row in the census (case 0006 R-030, K4): the
/// kebab-case family id, the rule ids the family stands for, and one
/// `KeyValuePair&lt;string, int&gt;` per variant of the family
/// (every variant id of the counter is present, at 0 when absent). The
/// pair carries the count directly so this type does not need to live in
/// the gate's workspace types - callers shape the row into the gate's
/// `CensusVariant` themselves.
/// </summary>
public sealed record VariantFamilyCount(string Family, IReadOnlyList<string> RuleIds, IReadOnlyList<KeyValuePair<string, int>> Counts);