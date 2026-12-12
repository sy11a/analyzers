using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record RepositoryAudit(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("ref")] string Ref,
    [property: JsonPropertyName("sha")] string Sha,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("projects")] int Projects,
    [property: JsonPropertyName("removedSeverityLines")] int RemovedSeverityLines,
    [property: JsonPropertyName("errors")] IReadOnlyList<string> Errors);