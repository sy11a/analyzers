using System.Diagnostics;

namespace Sy11a.Arch.Cli;

// Small process/path helpers shared by the restore runner and the solution
// loader. Mirrors Sy11a.Test's ProcessHelpers so the loader can kill a child
// that overruns its cancellation and so path comparisons stay on forward
// slashes regardless of host.
internal static class ProcessHelpers
{
    public static void KillProcessTree(Process process)
    {
        try { if (!process.HasExited) { process.Kill(entireProcessTree: true); } }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path).Replace('\\', '/');
        }
        catch (ArgumentException) { return path.Replace('\\', '/'); }
        catch (PathTooLongException) { return path.Replace('\\', '/'); }
        catch (NotSupportedException) { return path.Replace('\\', '/'); }
        catch (System.Security.SecurityException) { return path.Replace('\\', '/'); }
    }

    public static string NormalizeFullPath(string path) => NormalizePath(path);
}