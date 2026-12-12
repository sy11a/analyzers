namespace Sy11a.Arch.Catalog;

// R-021: each item of `smell` is one of two shapes — a SYA01xx/
// SYA02xx/SYA1201 rule, or one of the advisory signals of 0004 R-042.
internal abstract record CatalogSmell
{
    internal sealed record ByRule(string Rule) : CatalogSmell;

    internal sealed record ByAdvisory(string Advisory) : CatalogSmell;
}
