using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifSuppression
{
    [JsonPropertyName("kind")] public string? Kind { get; init; }
    [JsonPropertyName("justification")] public string? Justification { get; init; }
    [JsonPropertyName("properties")] public SarifSuppressionProperties? Properties { get; init; }
}
