using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SarifRun
{
    [JsonPropertyName("results")] public IReadOnlyList<SarifResult>? Results { get; init; }
}