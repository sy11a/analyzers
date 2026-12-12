using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

internal sealed record OverlapEntry(
    [property: JsonPropertyName("a")] string A,
    [property: JsonPropertyName("aPackage")] string APackage,
    [property: JsonPropertyName("b")] string B,
    [property: JsonPropertyName("bPackage")] string BPackage,
    [property: JsonPropertyName("shared")] int Shared,
    [property: JsonPropertyName("aLines")] int ALines,
    [property: JsonPropertyName("bLines")] int BLines);