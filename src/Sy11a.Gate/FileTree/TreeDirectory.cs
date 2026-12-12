namespace Sy11a.Gate.FileTree;

// The link-safe creation of a directory of the repository tree (#794):
// it grew out of TreeReportFile's directory creation, and the
// directories a run creates below the root go through it, so the order
// of the steps cannot drift between them: the directories of every
// gate's report path (through TreeReportFile), the test run directory
// `sy11a-test` resets and the project results directory it binds into
// the sandbox (#902), and the per-run directory of an affected
// `sy11a-lint` selection (SelectionRunDirectory, #880).
//
// The tree of the repository is untrusted: it is a checkout of a
// foreign repository, and a link below its root — a directory on the
// way to the target, or the target itself — would carry the creation
// outside it. The directory is therefore walked for such a link
// (TreeLinkWalk) before anything is created, the missing segments are
// created one at a time and each checked as it is made, and the way is
// walked again once the directory is there; a link found on either
// walk, or a segment that is not a plain directory, ends the creation.
// The part of the path above the root, and a path outside the tree
// altogether, is the caller's choice and is followed.
//
// A workspace that cannot hold the directory (a tracked file named
// `artifacts`, a read-only checkout) is a problem of the run, not a
// crash of the tool: the creation names it as a refusal, and the
// caller turns it into its report.
public static class TreeDirectory
{
    // The directory, or the refusal of a workspace that cannot hold it:
    // the way is walked first — a link below the root is refused before
    // any step could follow it —, the missing directories only then,
    // each on its own and checked before the next one is made, and the
    // way again once the directory is there, so a segment swapped in
    // the meantime is refused too.
    public static TreeWriteRefusal? Create(string directory, string repositoryRoot)
    {
        return WalkOnce(directory, repositoryRoot)
            ?? CreateDirectories(directory, repositoryRoot)
            ?? WalkOnce(directory, repositoryRoot);
    }

    // One walk of the directory: the first obstruction below the
    // repository root, as the refusal the caller names.
    private static TreeWriteRefusal? WalkOnce(string directory, string repositoryRoot)
        => TreeWriteMessages.FromObstruction(TreeLinkWalk.FirstObstruction(directory, repositoryRoot));

    // The missing directories of the path, created one segment at a
    // time and not by one `Directory.CreateDirectory` over the whole
    // path: each missing segment, from the deepest existing ancestor
    // down, is created on its own — a fresh clone's default path
    // (`artifacts/sy11a-*/…`) is created this way too — and checked
    // before the next one is made, so a segment planted as a link, or
    // swapped in in the meantime, is refused and not followed or built
    // on. A segment outside the repository root — an explicit fully
    // qualified output elsewhere — is created the same way but is not
    // link-checked against the tree: the user's choice of a place
    // outside is honoured as named.
    private static TreeWriteRefusal? CreateDirectories(string directory, string repositoryRoot)
    {
        // The missing segments, deepest first; they are created the
        // other way round, from the deepest existing ancestor down. The
        // scan stops at the first segment that is there; a file on the
        // way (`artifacts` tracked as a file) is no directory, so it is
        // itself in the missing list, and its own creation fails, as a
        // directory that cannot be created.
        List<string> missing = [];
        string current = directory;
        while (!Directory.Exists(current))
        {
            missing.Add(current);
            string? parent = Path.GetDirectoryName(current);
            if (parent is null)
            {
                break;
            }

            current = parent;
        }

        for (int i = missing.Count - 1; i >= 0; i--)
        {
            string segment = missing[i];
            try
            {
                _ = Directory.CreateDirectory(segment);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return TreeWriteMessages.Directory(ex.Message);
            }

            if (!PathBoundary.IsAtOrUnder(segment, repositoryRoot))
            {
                continue;
            }

            TreeWriteRefusal? refusal = CheckCreatedSegment(segment);
            if (refusal is not null)
            {
                return refusal;
            }
        }

        return null;
    }

    // The refusal for a created segment that is not a plain directory: a
    // link or a reparse point — planted where the directory was just
    // made, or swapped in in the meantime —, a segment whose state the
    // file system would not tell, or a file standing where a directory
    // of the report path should be. A plain directory is no refusal.
    private static TreeWriteRefusal? CheckCreatedSegment(string segment)
    {
        try
        {
            DirectoryInfo info = new(segment);
            if (!info.Exists)
            {
                return TreeWriteMessages.Directory(
                    $"a file stands where a directory of the report path should be: {segment}");
            }

            return info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                ? TreeWriteMessages.Link(new TreeObstruction(segment, segment, Unreadable: false))
                : null;
        }
        catch (IOException)
        {
            return TreeWriteMessages.Unreadable(new TreeObstruction(segment, segment, Unreadable: true));
        }
        catch (UnauthorizedAccessException)
        {
            return TreeWriteMessages.Unreadable(new TreeObstruction(segment, segment, Unreadable: true));
        }
    }
}
