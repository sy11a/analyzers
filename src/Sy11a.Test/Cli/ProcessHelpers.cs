using System.Diagnostics;

namespace Sy11a.Test.Cli;

// Small process/path helpers shared by the build runner, the test runner, the
// preflight checks and the selection (previously duplicated in each caller).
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
}
