namespace Sy11a.Docs.Rules;

// What a link points at, and what the rule does with it.
internal enum LinkTargetKind
{
    // The link is not checked: it names the network, or it names
    // nothing at all.
    NotChecked,

    // The link names a file of another repository.
    CrossRepository,

    // The link names a path of the machine, not a path of the repository.
    MachinePath,

    // The link uses a '\' as a separator.
    Backslash,

    // The link names the file that holds it.
    SameFile,

    // The link names a path of the repository.
    Path,
}
