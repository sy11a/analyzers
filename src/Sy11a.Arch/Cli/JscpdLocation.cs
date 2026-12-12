using System.Text.Json.Serialization;

namespace Sy11a.Arch.Cli;

// jscpd's `startLoc`/`endLoc`: a 1-based line plus a 0-based column. End is exclusive.
// Nullable because older jscpd releases do not always emit the column offsets; missing
// values are treated as "not below the minimum" by the gate.
internal sealed record JscpdLocation(
    [property: JsonPropertyName("line")] int? Line = null,
    [property: JsonPropertyName("column")] int? Column = null);
