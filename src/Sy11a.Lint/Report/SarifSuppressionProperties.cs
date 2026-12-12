using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifSuppressionProperties
{
    [JsonPropertyName("suppressionType")] public string? SuppressionType { get; init; }
}
