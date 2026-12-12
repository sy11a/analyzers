using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record RuleTextFile(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion = 0,
    [property: JsonPropertyName("rules")] Dictionary<string, RuleTextEntry>? Rules = null);