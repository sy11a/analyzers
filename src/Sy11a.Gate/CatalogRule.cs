namespace Sy11a.Gate;

public sealed record CatalogRule(
    string Id,
    string Title,
    string? Description,
    Uri? HelpUri,
    string? Why,
    string? Do,
    string? Not,
    bool Gated = false);
