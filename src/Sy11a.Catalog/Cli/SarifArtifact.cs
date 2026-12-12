using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SarifArtifact
{
    [JsonPropertyName("uri")] public string? Uri { get; init; }
}