using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record RuleTextEntry(
    [property: JsonPropertyName("why")] string? Why = null,
    [property: JsonPropertyName("do")] string? Do = null,
    [property: JsonPropertyName("not")] string? Not = null);