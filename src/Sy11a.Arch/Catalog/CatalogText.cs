namespace Sy11a.Arch.Catalog;

// R-021: the gate's own why/do/not (rule-text.json style); the schema makes all three non-empty.
internal sealed record CatalogText(string Why, string Do, string Not);
