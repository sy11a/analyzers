namespace Sy11a.Docs.Repository;

// The result of the resolution of a path of the repository to the regular
// file it names: the path of the file, or the reason the path does not
// resolve to one.
//
// The path is null when the resolution failed, and the failure is None
// when it did not: the two are never both set and never both null.
//
// The target is the text of the target of the link that failed: the start
// path of the resolution for a loop and for a start path the index holds
// no file of. It is empty when the path resolves and for a failure that
// read no target it could name.
internal sealed record ResolvedFile(string? Path, SymlinkFailure Failure, string Target);
