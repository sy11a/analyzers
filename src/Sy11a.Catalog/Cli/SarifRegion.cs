using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SarifRegion
{
    [JsonPropertyName("startLine")] public int? StartLine { get; init; }
    [JsonPropertyName("startColumn")] public int? StartColumn { get; init; }
}