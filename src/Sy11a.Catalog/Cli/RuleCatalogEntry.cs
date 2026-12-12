using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record RuleCatalogEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("package")] string Package);