using System.Text.Json.Serialization;

namespace Sy11a.Gate;

public sealed record EmbeddedRuleText(
    [property: JsonPropertyName("why")] string? Why = null,
    [property: JsonPropertyName("do")] string? Do = null,
    [property: JsonPropertyName("not")] string? Not = null);