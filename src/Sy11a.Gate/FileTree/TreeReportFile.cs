namespace Sy11a.Gate.FileTree;

// The link-safe write of a report file, the one every gate writes its
// report through (#794): it grew out of Deps' CheckReportWriter, and the
// gates call it so the order of the steps cannot drift between them. The
// bytes are the caller's — `writeContent` writes them — and the way they
// land on the disk is the one below, for every output path, the default
// one and the one `--output` names alike.
//
// The tree of the repository is untrusted: it is a checkout of a foreign
// repository, and a link below its root — a directory on the way to the
// report, or the report file itself — would carry the write outside it.
// Every output path is therefore walked for such a link (TreeLinkWalk)
// before anything is created, and once more after the directory is
// there; a link found on either walk ends the write. The part of the
// path above the root, and a path outside the tree altogether, is the
// caller's choice and is followed.
//
// The walk is not a lock: a concurrent process can swap a segment between
// the walk and the write. The second walk narrows the window, and the
// write by rename — a fresh temp file beside the target, then a move over
// the target — replaces a link at the target instead of writing through
// it; issue #703 tracks an openat/O_NOFOLLOW helper that closes the gap.
//
// A workspace that cannot hold the report (a tracked file named
// `artifacts`, a read-only checkout) is a problem of the run, not a
// crash of the tool: the write names it as a refusal, and the gate
// turns it into its SY-WORKSPACE report.
public static class TreeReportFile
{
    // The report file of the run, or the refusal of a workspace that
    // cannot hold it: the output path is cleared for links, the
    // directory is created, the bytes go through `writeContent`, and a
    // null return says the file is there. Any step that fails — a link
    // on the path, a segment that cannot be read, a directory that
    // cannot be created, a write that does not go through — is a
    // refusal the gate turns into its SY-WORKSPACE report.
    //
    // `overwrite: false` is the refuse-to-clobber mode of `sy11a-arch
    // init` (#880 review): the move onto the target is a no-replace
    // one, so a file planted at the target while the run was drafting
    // is refused — the EEXIST of the move is the refusal, not a
    // clobber — the contract the old create-new write kept. The move is
    // NoReplaceMove's: atomic on Linux, and refused on a file system
    // that has no atomic no-replace move, never a check then a rename.
    public static TreeWriteRefusal? Write(string outputPath, string repositoryRoot, Action<Stream> writeContent, bool overwrite = true)
    {
        string full = Path.GetFullPath(outputPath);
        return ClearOutputPath(full, repositoryRoot) ?? WriteReportFile(full, writeContent, overwrite);
    }

    // The bytes of the report, or the refusal of a write that does not go
    // through. The no-replace mode answers its own refusal when the move
    // found the target taken (NoReplaceMove); every other failure is the
    // write's own.
    private static TreeWriteRefusal? WriteReportFile(string outputPath, Action<Stream> writeContent, bool overwrite)
    {
        try
        {
            return WriteByRename(outputPath, writeContent, overwrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return TreeWriteMessages.Write(ex.Message);
        }
    }

    // The walk and the directory creation, in the one order that keeps
    // the write inside the tree: the directories are made by
    // TreeDirectory — its walk first, so a link below the root is
    // refused before any step could follow it; its missing segments one
    // at a time (a tracked file named `artifacts` or a read-only
    // checkout is a refusal, not a crash); its walk again once the
    // directory is there, so a segment swapped in the meantime is
    // refused too. The file itself is a segment of the way as well:
    // the walk of the full output path comes last, and a link at the
    // target is refused before the write could go through it or the
    // rename could land on it.
    private static TreeWriteRefusal? ClearOutputPath(string outputPath, string repositoryRoot)
    {
        string? directory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        return TreeDirectory.Create(directory, repositoryRoot)
            ?? TreeWriteMessages.FromObstruction(TreeLinkWalk.FirstObstruction(outputPath, repositoryRoot));
    }

    // The report lands at the target by a rename: the run writes a fresh
    // temp file beside the target — a name nobody can plant — and moves it
    // over the target, so a link at the target itself is replaced instead
    // of written through. The no-replace mode moves through NoReplaceMove,
    // whose move itself refuses a target somebody planted — atomically on
    // Linux, never by a check of the target followed by a rename (#1044,
    // PR #1038 delta nit 3). A failed or refused write leaves no temp file
    // behind.
    private static TreeWriteRefusal? WriteByRename(string outputPath, Action<Stream> writeContent, bool overwrite)
    {
        string? directory = Path.GetDirectoryName(outputPath);
        string tempPath = Path.Combine(
            string.IsNullOrEmpty(directory) ? "." : directory,
            $"{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                writeContent(stream);
            }

            if (overwrite)
            {
                File.Move(tempPath, outputPath, overwrite: true);
                return null;
            }

            // The temp name is removed on every outcome of the no-replace
            // move: after a rename it is gone already (the delete of a
            // missing file does nothing), after a refusal it is the
            // run's leftover, and after the link fallback whose own
            // unlink failed it is a second name of the report.
            TreeWriteRefusal? refused = NoReplaceMove.Move(tempPath, outputPath);
            TryDelete(tempPath);
            return refused;
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    // A temp file left behind after a failed write is not a report; it is
    // removed, and a removal that itself fails is not worth a new failure.
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
