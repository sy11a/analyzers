using System.Text.Json.Serialization;

namespace Sy11a.Arch.Cli;

// One clone jscpd reports: the two file sides, the language format, the clone kind, and the
// size in tokens and lines. `kind` discriminates the clone class (`exact`, `renamed`,
// `similar`, `gap`); `isNew` is the gate's truth (set by jscpd only with
// `--baseline-from-ref`, `--baseline`, `--changed` or `--update-baseline`). The gate never
// sets `--baseline` or `--changed` (decision 0006) so the only one it ever sees is
// `--baseline-from-ref`.
internal sealed record JscpdClone(
    [property: JsonPropertyName("firstFile")] JscpdFileSide? FirstFile = null,
    [property: JsonPropertyName("secondFile")] JscpdFileSide? SecondFile = null,
    [property: JsonPropertyName("format")] string? Format = null,
    [property: JsonPropertyName("kind")] string? Kind = null,
    [property: JsonPropertyName("lines")] int? Lines = null,
    [property: JsonPropertyName("tokens")] int? Tokens = null,
    [property: JsonPropertyName("isNew")] bool? IsNew = null,
    [property: JsonPropertyName("fragment")] string? Fragment = null);
