using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record AnalyzerFailureEntry(
    [property: JsonPropertyName("repository")] string Repository,
    [property: JsonPropertyName("message")] string Message);