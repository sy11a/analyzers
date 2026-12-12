using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record AtSnapshot(
    [property: JsonPropertyName("repositories")] IReadOnlyList<AtRepositoryEntry>? Repositories = null);