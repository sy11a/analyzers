using System.Text.Json.Serialization;

namespace Sy11a.Arch.Cli;

// One side of a clone jscpd reports: the file name, the head-side line range (1-based,
// inclusive), and the column offsets jscpd emits on `startLoc`/`endLoc` (column is 0-based,
// end exclusive). The line range locates findings; the columns are read by
// `DeclarationOnlySyntax` so the gate can map a jscpd span onto a Roslyn
// `TextSpan` and decide whether the side has fewer than `JscpdPolicy.MinTokens` tokens
// outside declaration-only syntax.
internal sealed record JscpdFileSide(
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("start")] int? Start = null,
    [property: JsonPropertyName("end")] int? End = null,
    [property: JsonPropertyName("startLoc")] JscpdLocation? StartLoc = null,
    [property: JsonPropertyName("endLoc")] JscpdLocation? EndLoc = null);
