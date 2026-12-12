using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SarifResult
{
    [JsonPropertyName("ruleId")] public string? RuleId { get; init; }
    [JsonPropertyName("level")] public string? Level { get; init; }
    [JsonPropertyName("message")] public SarifMessage? Message { get; init; }
    [JsonPropertyName("locations")] public IReadOnlyList<SarifLocation>? Locations { get; init; }
    [JsonPropertyName("suppressions")] public IReadOnlyList<SarifSuppression>? Suppressions { get; init; }
}