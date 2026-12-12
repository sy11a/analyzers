using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifRoot
{
    [JsonPropertyName("version")] public string Version { get; init; } = string.Empty;
    [JsonPropertyName("runs")] public IReadOnlyList<SarifRun>? Runs { get; init; }
}