namespace Sy11a.Gate.GitProcess;

// One entry of `git ls-tree -r -l -z --full-tree` (GitObjects.
// ListTreeAsync): the mode as git prints it (octal, `100644`), the
// type, the full object id, the size in bytes - null when git prints
// `-`, which no blob ever gets - and the repository-relative path,
// '/'-separated, exactly as git printed it.
public sealed record GitTreeEntry(
    string Mode,
    GitTreeEntryType Type,
    string Oid,
    long? Size,
    string Path);
