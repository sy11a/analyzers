using Sy11a.Gate.FileTree;

namespace Sy11a.Test.Cli;

// The results directory of a run: the link-safe reset (#794) that the run
// root and every project's directory go through. The walk comes first, and
// an obstruction — a link or an unreadable segment on the way to or at the
// directory — fails the reset before anything is deleted or created, for
// the sandbox gets this directory writable and a planted link would carry
// the recursive delete and the creation outside the tree.
internal static class TestRunDirectory
{
    // Deletes the directory and recreates it empty, both steps link-safe
    // (#794): the walk comes first, then the delete, then the creation
    // through TreeDirectory (its per-segment check and second walk; a
    // refusal is the failure). Returns the failure reason, or null on
    // success; a directory that survives the delete is a failure too, so a
    // stale result file can never be read as the current run's output.
    public static string? TryReset(string directory, string repositoryRoot)
    {
        TreeWriteRefusal? refusal = TreeWriteMessages.FromObstruction(TreeLinkWalk.FirstObstruction(directory, repositoryRoot));
        if (refusal is not null)
        {
            return refusal.Message;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException ex)
        {
            return ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            return ex.Message;
        }

        if (Directory.Exists(directory))
        {
            return "the directory still exists after the delete";
        }

        return TreeDirectory.Create(directory, repositoryRoot)?.Message;
    }
}
