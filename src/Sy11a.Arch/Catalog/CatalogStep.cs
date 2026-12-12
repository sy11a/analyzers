namespace Sy11a.Arch.Catalog;

// R-011, R-016: either a `mechanical` provider from the lab, or a `worker` step needing a model or the operator.
internal abstract record CatalogStep
{
    internal sealed record Mechanical(string Provider) : CatalogStep;

    internal sealed record Worker(string Intent) : CatalogStep;
}
