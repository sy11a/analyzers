using System.Text.Json.Serialization;

namespace Sy11a.Arch.Cli;

// The source-generated JSON contract of the load request (#1369 S2b), with
// the load result's strict reading rules (LoadResultJsonContext): the parent
// writes the request, the child refuses anything else.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false,
    MaxDepth = 8)]
[JsonSerializable(typeof(LoadRequest))]
internal sealed partial class LoadRequestJsonContext : JsonSerializerContext;
