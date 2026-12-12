using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifRegion
{
    [JsonPropertyName("startLine")] public int? StartLine { get; init; }
    [JsonPropertyName("startColumn")] public int? StartColumn { get; init; }
    [JsonPropertyName("endLine")] public int? EndLine { get; init; }
    [JsonPropertyName("endColumn")] public int? EndColumn { get; init; }
}