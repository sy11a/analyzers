using System.Globalization;
using System.Runtime.InteropServices;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// #1426: a directory the gate trusts what another account must not seed -
// the packages root outside $HOME the restore writes and the build reads,
// and since #1369 S3-1 the arch tool's host packages root outside $HOME
// (HostPackagesRootTrust; moved here from Sy11a.Lint for that) -
// held to the ownership rule of TmpEntryOwnership over its whole chain, so
// no other local account can have made it first or rename and replace it
// between runs:
//   - the directory itself is owned by the gate's account (not root: the
//     restore writes into it as that account) and no other account can
//     write to it (TmpEntryOwnership.Judge: no other-write bit, group-write
//     only for the user's own private group);
//   - every ancestor up to "/" is owned by the gate's account or root, and
//     another account can write to it only when it carries the sticky bit
//     (the shape of /tmp and /var/tmp: TmpEntryOwnership.JudgeMount), or it
//     passes the directory rule above (the user's own private group).
// The rule is TmpEntryOwnership's, not a second one: only the walk is here.
// The walk is UserDirectoryCreation's: from "/" one O_PATH descriptor at a
// time, every component opened inside its parent with O_DIRECTORY and
// O_NOFOLLOW, and each read with fstat on the descriptor - the facts are
// those of the directory the walk holds, a link on the way is refused by
// the kernel and never followed. A host where the read cannot run (not
// Linux, an architecture UnixStat declares no layout for, a libc without
// the export) or a read that fails is a refusal: a check that did not run
// is not a pass.
internal static class OwnedDirectoryChain
{
    private const string Check = "the packages root ownership check";

    // Null when the directory and every ancestor pass; the reason
    // otherwise, naming the path at fault with the owner and the mode read.
    internal static string? Refusal(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return TmpEntryOwnership.Guarded(Check, () => Walk(full, UnixIdentity.EffectiveUserId(), TmpEntryOwnership.OwnPrivateGroupId()));
    }

    private static string? Walk(string full, uint ownUid, uint? privateGroup)
    {
        string walked = Path.DirectorySeparatorChar.ToString();
        UnixDescriptor directory = UnixDescriptor.OpenWalkAnchor(walked, out int errno);
        try
        {
            if (directory.IsInvalid)
            {
                return $"{walked} cannot be opened: {Marshal.GetPInvokeErrorMessage(errno)}";
            }

            foreach (string segment in full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                if (Judged(directory, walked, ownUid, privateGroup, isTheDirectory: false) is { } ancestorRefusal)
                {
                    return ancestorRefusal;
                }

                string next = Path.Combine(walked, segment);
                UnixDescriptor child = UnixDescriptor.OpenWalkDirectoryAt(directory, segment, out errno);
                if (child.IsInvalid)
                {
                    child.Dispose();
                    return errno is UnixDescriptor.NotDirectory or UnixDescriptor.TooManyLinks
                        ? $"{next} is a symbolic link or not a directory, so the check does not follow it"
                        : $"{next} cannot be opened: {Marshal.GetPInvokeErrorMessage(errno)}";
                }

                directory.Dispose();
                directory = child;
                walked = next;
            }

            return Judged(directory, walked, ownUid, privateGroup, isTheDirectory: true);
        }
        finally
        {
            directory.Dispose();
        }
    }

    // One held directory judged by its own rule (the directory, or an
    // ancestor); the refusal names the path, its owner and its mode.
    private static string? Judged(UnixDescriptor directory, string walked, uint ownUid, uint? privateGroup, bool isTheDirectory)
    {
        (uint Uid, uint Gid, uint Mode)? facts = UnixStat.TryStatDescriptor(directory, out _) is { } read
            ? (read.Uid, read.Gid, read.Mode)
            : null;
        string? reason = isTheDirectory ? DirectoryRefusal(facts, ownUid, privateGroup) : AncestorRefusal(facts, ownUid, privateGroup);
        if (reason is null)
        {
            return null;
        }

        return facts is { } known
            ? $"{walked}{Described(known.Uid, known.Mode)} {reason}"
            : $"{walked} {reason}";
    }

    // " (owner N, mode M)" of one entry read through lstat (a link is
    // read as the link), or empty when the read cannot answer: the report
    // of an entry another rule refused (HostPackagesRootTrust's contents
    // walk, #1426), never a verdict of its own.
    internal static string OwnerAndMode(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (UnixStat.HostLimitation(Check) is not null)
        {
            return string.Empty;
        }

        try
        {
            return UnixStat.TryLStatOwnerAndMode(path) is { } facts ? Described(facts.Uid, facts.Mode) : string.Empty;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException || UnixStat.IsRefusableInteropFailure(ex))
        {
            return string.Empty;
        }
    }

    private static string Described(uint uid, uint mode)
        => $" (owner {uid.ToString(CultureInfo.InvariantCulture)}, mode {Convert.ToString((int)(mode & 0xFFF), 8)})";

    // The directory itself: the gate's account owns it, and the shared
    // entry rule finds no other account that can write to it.
    internal static string? DirectoryRefusal((uint Uid, uint Gid, uint Mode)? facts, uint ownUid, uint? privateGroup)
    {
        if (facts is { } read && read.Uid != ownUid)
        {
            return $"is owned by the account {read.Uid.ToString(CultureInfo.InvariantCulture)}, not by the gate's user ({ownUid.ToString(CultureInfo.InvariantCulture)})";
        }

        return TmpEntryOwnership.Judge(facts, ownUid, gid => gid == privateGroup);
    }

    // An ancestor: the shared entry rule, or the sticky shape of a host's
    // temp directory (owned by the gate's account or root, sticky when
    // another account can write to it).
    internal static string? AncestorRefusal((uint Uid, uint Gid, uint Mode)? facts, uint ownUid, uint? privateGroup)
    {
        return TmpEntryOwnership.Judge(facts, ownUid, gid => gid == privateGroup) is null
            ? null
            : TmpEntryOwnership.JudgeMount(facts, ownUid);
    }
}
