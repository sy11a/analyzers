using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifPhysicalLocation
{
    [JsonPropertyName("artifactLocation")] public SarifArtifactLocation? ArtifactLocation { get; init; }
    [JsonPropertyName("region")] public SarifRegion? Region { get; init; }
}