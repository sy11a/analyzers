using System.Text.Json.Serialization;

namespace Sy11a.Arch.Cli;

// The `statistics` block of jscpd's JSON reporter. The only field the gate looks at is
// `formats.<fmt>.newClones`; we keep the rest as raw JSON extension data.
internal sealed class JscpdStatistics
{
    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Formats { get; set; }
}