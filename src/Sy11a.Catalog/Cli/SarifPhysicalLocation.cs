using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SarifPhysicalLocation
{
    [JsonPropertyName("artifactLocation")] public SarifArtifact? ArtifactLocation { get; init; }
    [JsonPropertyName("region")] public SarifRegion? Region { get; init; }
}