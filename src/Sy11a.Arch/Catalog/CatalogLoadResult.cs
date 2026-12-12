namespace Sy11a.Arch.Catalog;

// Loader result: entries sorted by `id`, errors sorted by message; both may be empty.
internal sealed record CatalogLoadResult(
    IReadOnlyList<CatalogEntry> Entries,
    IReadOnlyList<string> Errors);
