namespace Sy11a.Git.ReleasePlease;

// The result of the parse: the commits the parse found, and the parts of the
// messages the parser could not read.
internal sealed record ParseResult(List<ConventionalCommit> Commits, List<ParseDrop> Drops);
