using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SarifRoot
{
    [JsonPropertyName("runs")] public IReadOnlyList<SarifRun>? Runs { get; init; }
}