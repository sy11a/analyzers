namespace Sy11a.Gate.FileTree;

// The first segment on the way to a path that is a link (or a reparse
// point), or that cannot be inspected. It is named two ways: `Path` is
// the real path of the segment, the place the walk resolved on its way
// to it, and `Spelled` is the caller's spelling of the output path up
// to and including the segment whose walk led to it.
public readonly record struct TreeObstruction(string Path, string Spelled, bool Unreadable)
{
    // The name a refusal says: the caller's spelling first, the one the
    // user recognises, and — when the walk reached the obstruction
    // through a link above the root, so the two spellings differ — the
    // real path it resolves to behind it, as the evidence.
    public string Named =>
        PathBoundary.SamePath(Spelled, Path) ? Path : $"{Spelled} (resolves to {Path})";
}
