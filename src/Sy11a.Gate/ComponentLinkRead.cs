using System.Globalization;
using System.Runtime.InteropServices;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// #1421: whether one path is a link, read so that a failure is an answer
// and never a pass. FileInfo.LinkTarget answers null - "no link" - for a
// path it cannot inspect (EACCES on a parent, ENAMETOOLONG, ELOOP): a
// link walk that used it passed a component it never read, and a root
// the gate could not see read as missing. On Linux the read is the
// gate's own lstat (UnixStat.TryLStatKeepingErrno), which keeps the
// errno: ENOENT is the one failure that means "not there"; every other
// failure, and a host where the read cannot run (UnixStat's
// limitations), is Unreadable, with the reason the caller's refusal
// names. Off Linux no sandbox runs (the sandbox decision refuses the
// platform before any plan), and the platform's own read stays: the
// link target as .NET reads it, an IOException or an access refusal
// being Unreadable.
public static class ComponentLinkRead
{
    private const string Check = "the sandbox's link walk (#1421)";

    // What one read found: a link, nothing at the path, or the reason it
    // could not be read; none of them is a real non-link entry.
    public static (bool IsLink, bool Missing, string? Unreadable) Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!OperatingSystem.IsLinux())
        {
            return ReadOffLinux(path);
        }

        if (UnixStat.HostLimitation(Check) is { } limitation)
        {
            return (false, false, limitation);
        }

        try
        {
            if (UnixStat.TryLStatKeepingErrno(path, out int errno) is { } facts)
            {
                return (UnixStat.IsSymbolicLink(facts.Mode), false, null);
            }

            return errno is UnixDescriptor.NoEntry
                ? (false, true, null)
                : (false, false, $"lstat failed with errno {errno.ToString(CultureInfo.InvariantCulture)}: {Marshal.GetPInvokeErrorMessage(errno)}");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return (false, false, UnixStat.MissingExportLimitation(Check));
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            return (false, false, UnixStat.InteropFailureLimitation(Check, ex));
        }
    }

    private static (bool IsLink, bool Missing, string? Unreadable) ReadOffLinux(string path)
    {
        try
        {
            FileInfo info = new(path);
            return info.LinkTarget is not null
                ? (true, false, null)
                : (false, !info.Exists && !Directory.Exists(path), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, false, ex.Message);
        }
    }
}
