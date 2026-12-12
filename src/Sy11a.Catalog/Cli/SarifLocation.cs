using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SarifLocation
{
    [JsonPropertyName("physicalLocation")] public SarifPhysicalLocation? PhysicalLocation { get; init; }
}