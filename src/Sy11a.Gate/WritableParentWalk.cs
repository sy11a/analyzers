using System.Runtime.InteropServices;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// #1447: the folders above a directory that the gate's own account can
// write. Sandboxed repository code runs as that account over --dev-bind / /,
// so wherever no read-only bind or tmpfs covers a folder above a directory
// the gate binds read-only, the code can rename that folder away and plant
// another tree at the old spelling - for the next run, which pins and binds
// whatever the spelling reaches then. The walk is UserDirectoryCreation's
// shape: from "/" one O_PATH descriptor at a time, every component opened
// inside its parent with O_DIRECTORY and O_NOFOLLOW (a link on the way is
// refused by the kernel, never followed), and each held directory asked
// the kernel whether the effective account may write it (faccessat2 on the
// descriptor: the mode, the groups, the ACLs, a read-only mount and root's
// override all count) - and, since the sandboxed code runs as that account
// and an owner may always chmod, a folder the account owns counts as
// writable whatever its mode, unless it lies on a read-only mount
// (fstat and fstatvfs on the same descriptor). The directory itself is not judged: the caller binds
// it read-only. A host where the walk cannot run, a component that cannot
// be opened and an access check that does not answer are refusals in the
// caller's words: a check that did not run is not a pass.
internal static class WritableParentWalk
{
    private const string Check = "the workspace parent check";

    // The first folder from "/" down to the direct parent of `path` (a
    // fully qualified real path) that the gate's account can write (or
    // make writable: it owns it), or
    // null when there is none. `cannotCheck` builds the refusal from the
    // reason the walk could not answer.
    internal static string? FirstWritableParent(string path, Func<string, string> cannotCheck)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(cannotCheck);
        if (UnixStat.HostLimitation(Check) is { } limitation)
        {
            throw new BuildSandboxException(cannotCheck(limitation));
        }

        string? answer;
        string? reason;
        try
        {
            (answer, reason) = Walk(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new BuildSandboxException(cannotCheck(UnixStat.MissingExportLimitation(Check)), ex);
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            throw new BuildSandboxException(cannotCheck(UnixStat.InteropFailureLimitation(Check, ex)), ex);
        }

        return reason is null ? answer : throw new BuildSandboxException(cannotCheck(reason));
    }

    // (the first writable parent or null, null) when the walk answered;
    // (null, the reason) when it could not.
    private static (string? Writable, string? Reason) Walk(string full)
    {
        string walked = Path.DirectorySeparatorChar.ToString();
        UnixDescriptor directory = UnixDescriptor.OpenWalkAnchor(walked, out int errno);
        try
        {
            if (directory.IsInvalid)
            {
                return (null, $"{walked} cannot be opened: {Marshal.GetPInvokeErrorMessage(errno)}");
            }

            string[] segments = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            for (int index = 0; index < segments.Length; index++)
            {
                (bool writable, string? unanswered) = Writable(directory, walked);
                if (unanswered is not null || writable)
                {
                    return (unanswered is null ? walked : null, unanswered);
                }

                if (index == segments.Length - 1)
                {
                    break;
                }

                string next = Path.Combine(walked, segments[index]);
                UnixDescriptor child = UnixDescriptor.OpenWalkDirectoryAt(directory, segments[index], out errno);
                if (child.IsInvalid)
                {
                    child.Dispose();
                    return (null, errno is UnixDescriptor.NotDirectory or UnixDescriptor.TooManyLinks
                        ? $"{next} is a symbolic link or not a directory, so the check does not follow it"
                        : $"{next} cannot be opened: {Marshal.GetPInvokeErrorMessage(errno)}");
                }

                directory.Dispose();
                directory = child;
                walked = next;
            }

            return (null, null);
        }
        finally
        {
            directory.Dispose();
        }
    }

    // Writable now (the kernel's access answer: the mode, the groups, the
    // ACLs), or able to be made writable: a folder the gate's account owns
    // can be chmod-ed u+w by the sandboxed code, which runs as that
    // account, unless it lies on a read-only mount (chmod there is EROFS,
    // inside bwrap's --dev-bind / / too).
    private static (bool Writable, string? Unanswered) Writable(UnixDescriptor directory, string walked)
    {
        int errno = directory.AccessWrite();
        if (errno is 0)
        {
            return (true, null);
        }

        if (errno is not (UnixDescriptor.PermissionDenied or UnixDescriptor.ReadOnlyFileSystem))
        {
            return (false, $"the write access of {walked} cannot be checked: {Marshal.GetPInvokeErrorMessage(errno)}");
        }

        if (UnixStat.TryStatDescriptor(directory, out errno) is not { } facts)
        {
            return (false, $"the owner of {walked} cannot be read: {Marshal.GetPInvokeErrorMessage(errno)}");
        }

        return facts.Uid == RootUserAdvisory.EffectiveUserId() ? OwnedWritable(directory, walked) : (false, null);
    }

    // An owned folder: writable unless its mount is read-only.
    private static (bool Writable, string? Unanswered) OwnedWritable(UnixDescriptor directory, string walked)
    {
        int errno = directory.ReadOnlyMount(out bool readOnly);
        return errno is 0
            ? (!readOnly, null)
            : (false, $"the mount of {walked} cannot be read: {Marshal.GetPInvokeErrorMessage(errno)}");
    }
}
