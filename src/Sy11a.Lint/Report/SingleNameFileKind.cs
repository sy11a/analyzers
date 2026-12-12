namespace Sy11a.Lint.Report;

// What the one read of a gate-verified file answered (SingleNameFile).
internal enum SingleNameFileKind
{
    // A regular file with one name; the hash is in the answer.
    Hashed,

    // Not a regular file, not readable, not reached, or a host the read
    // cannot run on: the callers' "missing".
    Missing,

    // The name is not in its directory (ENOENT at the file's own open, and
    // nothing else - a dangling link is the link answer, a directory gone
    // on the way is Missing): the one answer an optional file may be
    // skipped on (GateFilesCheck's sibling targets); "missing" elsewhere.
    NotFound,

    // A symbolic link at the file's own name; never followed.
    Link,

    // A regular file with more than one name (a hard link); the count is in the answer.
    SecondName,
}
