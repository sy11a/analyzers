namespace Sy11a.Lint.Tests;

/// <summary>
/// The private NuGet http cache folders of test processes (issue #399): concurrent restores that share the user-wide http
/// cache fail under load, so every test process restores through a folder of its own. The folders live under the user's
/// cache directory, not the temp path (which can be RAM), are deleted when their process ends, and the ones a killed run
/// left behind are swept by the next process. The process-wide folder itself is wired in <c>ChildProcess</c>; this
/// file holds only the parts that take their root and clock as parameters, so that small tests can pin them.
/// </summary>
public static class PrivateHttpCache
{
    /// <summary>
    /// A folder under the root whose last write is older than this is left over from a killed run.
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(1);

    private const string FolderName = "sy11a-test-http";

    /// <summary>
    /// The root of the private http caches: <c>$XDG_CACHE_HOME/sy11a-test-http</c> when <paramref name="xdgCacheHome"/> is an
    /// absolute path (the XDG spec ignores a relative one), otherwise <c>&lt;home&gt;/.cache/sy11a-test-http</c>.
    /// </summary>
    public static string Root(string? xdgCacheHome, string home)
    {
        string cacheHome = !string.IsNullOrEmpty(xdgCacheHome) && Path.IsPathRooted(xdgCacheHome)
            ? xdgCacheHome
            : Path.Combine(home, ".cache");
        return Path.Combine(cacheHome, FolderName);
    }

    /// <summary>
    /// Sweeps the stale folders under <paramref name="root"/> (see <see cref="Sweep"/>) and creates a new folder for the
    /// process <paramref name="processId"/> there; returns its path.
    /// </summary>
    public static string Create(string root, int processId, DateTime nowUtc)
    {
        _ = Directory.CreateDirectory(root);
        Sweep(root, nowUtc);
        string folder = Path.Combine(root, processId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// Deletes every folder under <paramref name="root"/> whose last write is more than <see cref="StaleAfter"/> before
    /// <paramref name="nowUtc"/>; a folder that cannot be deleted is left for a later sweep.
    /// </summary>
    public static void Sweep(string root, DateTime nowUtc)
    {
        DateTime cutoff = nowUtc - StaleAfter;
        foreach (string folder in Directory.GetDirectories(root))
        {
            if (Directory.GetLastWriteTimeUtc(folder) < cutoff)
            {
                Delete(folder);
            }
        }
    }

    /// <summary>
    /// Deletes <paramref name="folder"/> and everything in it, best effort: a folder that is gone already, or that cannot be
    /// deleted, is no error (the cleanup runs at process exit, where nothing may throw).
    /// </summary>
    public static void Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
