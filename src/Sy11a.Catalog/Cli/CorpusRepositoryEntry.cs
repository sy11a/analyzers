using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Cli;

// One repository of the corpus file. `url` and `commit` (#913) are the
// fetch's provenance, the operator's word in the corpus file: the fetch
// goes to that https URL alone and takes that commit alone, never the
// host or the ref the clone at `path` names in its own config. `path`
// and `ref` stay for --no-fetch and --at, which read the local clone.
internal sealed record CorpusRepositoryEntry(
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("path")] string? Path = null,
    [property: JsonPropertyName("sha")] string? Sha = null,
    [property: JsonPropertyName("ref")] string? Ref = null,
    [property: JsonPropertyName("solution")] string? Solution = null,
    [property: JsonPropertyName("projects")] IReadOnlyList<string>? Projects = null,
    [property: JsonPropertyName("url")] string? Url = null,
    [property: JsonPropertyName("commit")] string? Commit = null);
