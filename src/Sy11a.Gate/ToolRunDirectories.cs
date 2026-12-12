namespace Sy11a.Gate;

// The removal of a sandboxed step's per-run directory (#1369): the
// restore's (its HTTP cache and $HOME throwaways), the load child's (the
// request, the results and the throwaways) and the run's packages folder.
// Nothing in one outlives its step. A directory that cannot be removed is
// left to the temp folder's own cleanup, never a reason to fail a run that
// passed. Moved here from the arch's RunDirectories (#1369 S4-1a), so that
// sy11a-test removes its folders the same way.
public static class ToolRunDirectories
{
    public static void Delete(DirectoryInfo runDirectory)
    {
        ArgumentNullException.ThrowIfNull(runDirectory);
        try
        {
            runDirectory.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
