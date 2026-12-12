using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record AuditDocument(
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("sdkVersion")] string SdkVersion,
    [property: JsonPropertyName("repositories")] IReadOnlyList<RepositoryAudit> Repositories,
    [property: JsonPropertyName("rules")] IReadOnlyList<RuleOutput> Rules,
    [property: JsonPropertyName("overlaps")] IReadOnlyList<OverlapEntry> Overlaps,
    [property: JsonPropertyName("analyzerFailures")] IReadOnlyList<AnalyzerFailureEntry> AnalyzerFailures);