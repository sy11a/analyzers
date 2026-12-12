using System.Text.Json.Serialization;

namespace Sy11a.Gate;

public sealed record EmbeddedRuleDecision(
    [property: JsonPropertyName("severity")] string? Severity = null);
