using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifRule
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("shortDescription")] public SarifMessage? ShortDescription { get; init; }
    [JsonPropertyName("fullDescription")] public SarifMessage? FullDescription { get; init; }
    [JsonPropertyName("helpUri")] public string? HelpUri { get; init; }
}