namespace Sy11a.Arch.Catalog;

// Plan Q2: a closed vocabulary fact the CLI computes (`applies_when` / `avoid_when`); the schema enforces "exactly one known key".
internal abstract record CatalogCondition
{
    internal sealed record MetricAtOrOver(string Rule) : CatalogCondition;

    internal sealed record PublicApi(bool Value) : CatalogCondition;

    internal sealed record InLayerWithShape(string Shape) : CatalogCondition;
}
