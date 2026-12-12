using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

internal sealed record SarifTool
{
    [JsonPropertyName("driver")] public SarifDriver? Driver { get; init; }
}