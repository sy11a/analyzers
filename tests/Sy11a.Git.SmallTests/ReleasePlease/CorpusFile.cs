using System.Text.Json.Nodes;

namespace Sy11a.Git.SmallTests.ReleasePlease;

/// <summary>
/// One corpus file: its header and its entries.
/// </summary>
internal sealed record CorpusFile(string Name, JsonNode Header, IReadOnlyList<CorpusEntry> Entries);
