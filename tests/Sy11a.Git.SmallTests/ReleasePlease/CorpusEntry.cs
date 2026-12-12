using System.Text.Json.Nodes;

namespace Sy11a.Git.SmallTests.ReleasePlease;

/// <summary>
/// One entry of the oracle corpus: a message, the body of its pull request and what release-please 17.11.2 really did with it.
/// </summary>
internal sealed record CorpusEntry(string Id, string Message, string? PullRequestBody, JsonNode Expected);
