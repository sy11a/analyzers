using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifMessage
{
    [JsonPropertyName("text")] public string Text { get; init; } = string.Empty;
}