using System.Runtime.InteropServices;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Lint.Report;

// #1417, the review's m1: the missing directories of a path the caller held
// to its own spelling (WorkingDirectorySpelling) made without following a
// link planted after that check. A spelling check followed by a mkdir by
// path had a window in between: mkdir follows a link on any component above
// the last, and the BCL takes EEXIST on a link to a directory as success, so
// a link swapped in there got the directories made at its target.
//
// Here the way is walked from "/" one directory descriptor at a time, every
// component opened relative to the one before it with O_DIRECTORY and
// O_NOFOLLOW (UnixDescriptor, TreeFileRead's shape) and O_PATH - the walk
// reads no entry, so a search-only (0711) ancestor is walked as mkdir by
// path would walk it (the review of b2ea59c0c, A): the spelling check
// proved the existing part has no link, and the walk holds that at the
// moment of the creation - a link on the way is refused by the kernel, never
// followed. The first missing name and every one below it are made with
// mkdirat inside the descriptor of their parent, then opened the same way
// and read with fstat: each must be a directory owned by the account the
// gate runs as. A name taken in between (EEXIST: another gate run made the
// same root at the same moment) is opened and read the same way and adopted
// only when it is a directory that account owns; a link, a file or a
// directory of another account is refused (the review of b2ea59c0c, B).
//
// On Linux with an architecture UnixStat declares no layout for, the walk
// cannot run and the creation is refused (fail closed). Only off Linux -
// where no restore sandbox binds the root - are the missing directories made
// by path, one at a time, as before.
internal static class UserDirectoryCreation
{
    private const string Check = "the link-safe creation of the packages root";

    // Null when the directory and its missing ancestors were made (or were
    // all there), the reason otherwise.
    internal static string? CreateMissing(string path, UnixFileMode mode)
    {
        ArgumentNullException.ThrowIfNull(path);

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!OperatingSystem.IsLinux())
        {
            return CreateByPath(full, mode);
        }

        if (UnixStat.HostLimitation(Check) is { } limitation)
        {
            return limitation;
        }

        try
        {
            return CreateOnHost(full, (uint)mode, RootUserAdvisory.EffectiveUserId());
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            return UnixStat.InteropFailureLimitation(Check, ex);
        }
    }

    private static string? CreateOnHost(string full, uint mode, uint uid)
    {
        string[] segments = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        UnixDescriptor directory = UnixDescriptor.OpenWalkAnchor(Path.DirectorySeparatorChar.ToString(), out int errno);
        try
        {
            if (directory.IsInvalid)
            {
                return Marshal.GetPInvokeErrorMessage(errno);
            }

            string walked = Path.DirectorySeparatorChar.ToString();
            bool creating = false;
            foreach (string segment in segments)
            {
                walked = Path.Combine(walked, segment);
                (UnixDescriptor? next, string? refused) = creating
                    ? MakeOne(directory, segment, walked, mode, uid)
                    : OpenExisting(directory, segment, walked, mode, uid, out creating);
                if (next is null)
                {
                    return refused;
                }

                directory.Dispose();
                directory = next;
            }

            return null;
        }
        finally
        {
            directory.Dispose();
        }
    }

    // A component of the way that should exist: opened without following
    // it; a name that is not there starts the creation at it.
    private static (UnixDescriptor? Next, string? Refused) OpenExisting(
        UnixDescriptor directory, string segment, string walked, uint mode, uint uid, out bool creating)
    {
        creating = false;
        UnixDescriptor next = UnixDescriptor.OpenWalkDirectoryAt(directory, segment, out int errno);
        if (!next.IsInvalid)
        {
            return (next, null);
        }

        next.Dispose();
        if (errno is not UnixDescriptor.NoEntry)
        {
            return (null, WayRefusal(walked, errno));
        }

        creating = true;
        return MakeOne(directory, segment, walked, mode, uid);
    }

    // One missing name: made inside its parent's descriptor, opened without
    // following it, and held to a directory the gate's own account owns. A
    // name another run made first (EEXIST) is held to the same and adopted.
    private static (UnixDescriptor? Next, string? Refused) MakeOne(UnixDescriptor directory, string segment, string walked, uint mode, uint uid)
    {
        int made = UnixDescriptor.MakeDirectoryAt(directory, segment, mode);
        if (made is not (0 or UnixDescriptor.AlreadyExists))
        {
            return (null, $"{walked}: {Marshal.GetPInvokeErrorMessage(made)}");
        }

        UnixDescriptor next = UnixDescriptor.OpenWalkDirectoryAt(directory, segment, out int errno);
        if (next.IsInvalid)
        {
            next.Dispose();
            return (null, WayRefusal(walked, errno));
        }

        if (UnixStat.TryStatDescriptor(next, out _) is not { } held || !UnixStat.IsDirectory(held.Mode) || held.Uid != uid)
        {
            next.Dispose();
            return (null, made is 0
                ? $"{walked} is not the directory the gate made (it was swapped after its creation)"
                : $"{walked} was made by someone else meanwhile and is not a directory the gate's account owns, so it is not adopted");
        }

        return (next, null);
    }

    // A component the kernel would not open with O_NOFOLLOW: a link or a
    // file standing in the way (ENOTDIR, ELOOP), or the kernel's own refusal.
    private static string WayRefusal(string walked, int errno)
    {
        return errno is UnixDescriptor.NotDirectory or UnixDescriptor.TooManyLinks
            ? $"{walked} is a symbolic link or not a directory, so the creation does not follow it"
            : $"{walked}: {Marshal.GetPInvokeErrorMessage(errno)}";
    }

    // Off Linux: each missing directory, the first missing ancestor first,
    // made by path (Directory.CreateDirectory gives its mode to the last
    // directory only, so each is made on its own).
    private static string? CreateByPath(string full, UnixFileMode mode)
    {
        // Not reached in the gate: RestoreHomeBinds refuses a missing packages
        // root on Windows before it calls the creation. The guard stays for
        // CA1416 - Directory.CreateDirectory with a mode is unsupported on
        // Windows, and the analyzer sees the guard in this method only.
        if (OperatingSystem.IsWindows())
        {
            return "this platform has no Unix file modes to create it user-only with";
        }

        Stack<string> missing = new();
        for (string? directory = full; directory is { Length: > 0 } && !Directory.Exists(directory); directory = Path.GetDirectoryName(directory))
        {
            missing.Push(directory);
        }

        try
        {
            foreach (string directory in missing)
            {
                _ = Directory.CreateDirectory(directory, mode);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }

        return null;
    }
}
