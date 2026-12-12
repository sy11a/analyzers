namespace Sy11a.Opsec.Inputs;

// The entries to scan and the skips the header counts (R-003, R-013): the file blobs, the
// symbolic links whose target blobs the scan reads as tracked content, and the gitlinks
// whose paths the scan reads while their content - the tree of another repository - stays
// unread (R-004: the path is tracked content too, and the header counts the content skip).
internal sealed record ScanSet(IReadOnlyList<IndexEntry> Blobs, IReadOnlyList<IndexEntry> Gitlinks, IReadOnlyList<IndexEntry> Symlinks);
