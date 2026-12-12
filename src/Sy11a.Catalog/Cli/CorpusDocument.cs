using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record CorpusDocument(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion = 0,
    [property: JsonPropertyName("repositories")] IReadOnlyList<CorpusRepositoryEntry>? Repositories = null);