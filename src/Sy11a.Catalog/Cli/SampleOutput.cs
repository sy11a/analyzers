using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SampleOutput(
    [property: JsonPropertyName("repository")] string Repository,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("code")] string? Code);