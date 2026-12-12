using System.Text.Json.Serialization;

namespace Sy11a.Arch.Cli;

// The one source-generated JSON contract of the load result (#1369 S2b),
// used by the writer and the reader alike. The reader's half is the strict
// one: a member the schema does not have, a missing or null required
// member, a repeated property name, a comment, a trailing comma or a
// nesting deeper than LoadResultBounds.MaxDepth is a JsonException, which
// the reader refuses as SY-SANDBOX. Enums are written by name; a number or
// a flag combination that names no defined value still parses, so the
// validator checks every enum with Enum.IsDefined.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false,
    MaxDepth = LoadResultBounds.MaxDepth)]
[JsonSerializable(typeof(LoadResult))]
internal sealed partial class LoadResultJsonContext : JsonSerializerContext;
