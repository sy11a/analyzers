namespace Sy11a.Docs.Repository;

// One entry of the git index (case 0009 R-005): the path, the mode and the
// object the index holds for it.
//
// The mode is the one of the index, never the one of the disk: on a clone
// with core.symlinks=false the file on disk is a regular file of nine bytes,
// while the index still holds the mode of the link (S-1).
internal sealed record IndexEntry(string Path, string Mode, string ObjectId)
{
    // The mode of a symbolic link.
    public bool IsSymlink => Mode is "120000";

    // The mode of a regular file with the executable bit.
    public bool IsExecutable => Mode is "100755";

    // The mode of a regular file, with or without the executable bit.
    public bool IsRegular => Mode is "100644" or "100755";

    // The mode of a submodule: a gitlink, not a file of this repository.
    public bool IsSubmodule => Mode is "160000";
}
