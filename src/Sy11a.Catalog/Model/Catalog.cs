namespace Sy11a.Catalog.Model;

internal sealed record Catalog(
    int SchemaVersion,
    IReadOnlyList<Source> Sources,
    IReadOnlyList<RuleEntry> Rules);