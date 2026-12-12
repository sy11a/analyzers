using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record AtRepositoryEntry(
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("sha")] string? Sha = null);