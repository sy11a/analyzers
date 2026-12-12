using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifDriver
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("version")] public string? Version { get; init; }
    [JsonPropertyName("rules")] public IReadOnlyList<SarifRule>? Rules { get; init; }
}