namespace Sy11a.Arch.Catalog;

// R-020, R-021: one entry record, the shape a YAML file maps to after the loader validates it.
internal sealed record CatalogEntry(
    string Id,
    CatalogKind Kind,
    CatalogSource Source,
    CatalogText Text,
    IReadOnlyList<CatalogSmell> Smells,
    IReadOnlyList<CatalogCondition> AppliesWhen,
    IReadOnlyList<CatalogCondition> AvoidWhen,
    IReadOnlyList<CatalogStep> Steps,
    IReadOnlyList<CatalogMetricEffect> EffectOnMetrics,
    IReadOnlyList<string> Verify,
    IReadOnlyList<string> ConflictsWith,
    IReadOnlyList<string> ManifestRequires,
    string? Template);
