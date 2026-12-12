using System.Text.Json.Serialization;

namespace Sy11a.Gate;

public sealed record EmbeddedRuleFile(
    [property: JsonPropertyName("rules")] IReadOnlyList<EmbeddedRuleEntry>? Rules = null);