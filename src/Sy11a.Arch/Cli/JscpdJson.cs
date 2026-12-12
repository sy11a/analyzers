using System.Text.Json;

namespace Sy11a.Arch.Cli;

// The shared `JsonSerializerOptions` for parsing jscpd's JSON reporter output. The gate does
// not validate every field; a missing field is an empty value, not a parse failure. The
// kinds sy11a-arch looks at are `exact`, `renamed` (Type 1/2, gate scope) and `similar`,
// `gap` (Type 3, advisory).
internal static class JscpdJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };
}