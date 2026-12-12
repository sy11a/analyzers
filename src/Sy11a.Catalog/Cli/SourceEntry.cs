using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record SourceEntry(
    [property: JsonPropertyName("package")] string Package,
    [property: JsonPropertyName("version")] string Version);