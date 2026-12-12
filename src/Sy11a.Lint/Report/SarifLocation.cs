using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifLocation
{
    [JsonPropertyName("physicalLocation")] public SarifPhysicalLocation? PhysicalLocation { get; init; }
}