using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifArtifactLocation
{
    [JsonPropertyName("uri")] public string? Uri { get; init; }
    [JsonPropertyName("uriBaseId")] public string? UriBaseId { get; init; }
}