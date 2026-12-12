namespace Sy11a.Docs.Repository;

// The reason a path of the repository does not resolve to a regular file
// of it (case 0009 R-030, R-040).
//
// The resolver names the reason, and the rule that reads the resolution
// writes the message of it: the repository layer holds no text of a
// finding.
internal enum SymlinkFailure
{
    // The path resolves to a regular file of the repository.
    None,

    // The target of a link points outside of the repository.
    LeavesRepository,

    // The target of a link is no tracked file of the repository: an
    // untracked path, an empty target or a gitlink.
    NotTracked,

    // The target of a link is above the bound of a target: no system
    // follows a path that long, and the link is dangling, but no
    // target was read that a message could name.
    TargetTooLong,

    // The links of a path point at each other: the chain has no end.
    Loop,
}
