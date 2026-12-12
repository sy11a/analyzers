namespace Sy11a.Arch.Catalog;

// R-021: one expected direction for a metric after the entry's steps; loader sorts by metric ordinal.
internal sealed record CatalogMetricEffect(string Metric, string Direction);
