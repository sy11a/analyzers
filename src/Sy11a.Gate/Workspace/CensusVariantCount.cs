namespace Sy11a.Gate.Workspace;

// One site count for one variant of one variant family (R-030, K2): how
// many sites in the repository the counter saw for that variant. Family
// and variant ids only - the census file holds counts, rule ids and ids,
// no paths.
public sealed record CensusVariantCount(string Variant, int Sites);