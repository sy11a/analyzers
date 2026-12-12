using System.Text.Json.Serialization;

namespace Sy11a.Arch.Cli;

// The root of jscpd's JSON reporter: the `duplicates` list and the `statistics` block.
// jscpd's JSON is a stable shape but the gate does not validate every field; a missing field
// is an empty value, not a parse failure.
internal sealed class JscpdReport
{
    [JsonPropertyName("duplicates")]
    public List<JscpdClone>? Duplicates { get; set; }

    [JsonPropertyName("statistics")]
    public JscpdStatistics? Statistics { get; set; }
}