using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record CatalogDocument
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; init; }
    [JsonPropertyName("sources")] public IReadOnlyList<SourceEntry>? Sources { get; init; }
    [JsonPropertyName("rules")] public IReadOnlyList<RuleCatalogEntry> Rules { get; init; } = [];
}