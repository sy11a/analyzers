using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record RuleOutput(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("package")] string Package,
    [property: JsonPropertyName("hits")] int Hits,
    [property: JsonPropertyName("byRepository")] Dictionary<string, int> ByRepository,
    [property: JsonPropertyName("suppressed")] Dictionary<string, int> Suppressed,
    [property: JsonPropertyName("samples")] IReadOnlyList<SampleOutput> Samples);