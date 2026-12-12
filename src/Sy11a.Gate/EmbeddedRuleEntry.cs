using System.Text.Json.Serialization;

namespace Sy11a.Gate;

public sealed record EmbeddedRuleEntry(
    [property: JsonPropertyName("id")] string? Id = null,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("helpUri")] string? HelpLink = null,
    [property: JsonPropertyName("text")] EmbeddedRuleText? Text = null,
    [property: JsonPropertyName("decision")] EmbeddedRuleDecision? Decision = null);
