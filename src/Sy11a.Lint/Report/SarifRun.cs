using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifRun
{
    [JsonPropertyName("tool")] public SarifTool? Tool { get; init; }
    [JsonPropertyName("results")] public IReadOnlyList<SarifResult>? Results { get; init; }
}