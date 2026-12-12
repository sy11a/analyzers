using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SarifSuppression
{
    [JsonPropertyName("kind")] public string? Kind { get; init; }
}