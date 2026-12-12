using System.ComponentModel;
using System.Diagnostics;

namespace Sy11a.Catalog;

internal static class ProcessCleanup
{
    public static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Process was disposed or already exited: nothing to kill.
        }
        catch (Win32Exception)
        {
            // Failed to signal termination; safe to ignore during cleanup.
        }
    }
}