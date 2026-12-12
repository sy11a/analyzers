using System.Globalization;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// The ownership rule for a build input the sandbox binds back from under a
// tmpfs mount (#486, #550, #1043): a repository NuGet.config can name a
// directory under /tmp as a feed, and the walk-up finds build files under
// /tmp, so another local user could plant what the sandboxed restore and
// build then read. An entry (a directory on the path, or the file or feed
// itself) is refused when
//   - another account owns it (neither the gate's user nor root), or
//   - any account but the owner can write to it: the other-write bit, or the
//     group-write bit unless the group is the gate's user's own private group
//     (the umask-002 convention of Debian and Ubuntu, UnixIdentity).
// The two allowances (root's entries, the user's own private group) are the
// rule GateNuGetConfig applies to the private root's chain (DirectoryRefusal,
// FileIsOwn): that rule is the shared source, and the two must not drift apart.
// There is deliberately no separate rule for the temp root of another sy11a
// run (#550-1): a run of the same user discloses nothing to another account,
// and a run of another account is refused by the ownership rule above.
// The sticky /tmp itself is no entry of this rule: the callers walk only the
// components below the mount. The mount has a rule of its own (MountRefusal,
// #1220): the check-to-bind argument relies on a mount owned by root (or by
// the user, in a sandbox's own /tmp) whose other-writable form carries the
// sticky bit (/tmp 1777, /run/user 0755), so another account can neither
// rename nor replace the user's entries in it. The mount is stat'ed once per
// process, and a mount that is not so is refused. A host where the stat
// cannot run, or a path it cannot answer for, is a refusal too: a check that
// did not run is not a pass.
// The stat is the gate's one libc read (Sy11a.Gate.FileTree.UnixStat).
internal static class TmpEntryOwnership
{
    private const string Check = "the sandbox bind ownership check";
    private const uint GroupWriteBit = 0x10;
    private const uint OtherWriteBit = 0x2;
    private const uint StickyBit = 0x200;

    // The mount verdicts already read, one per mount (the mount does not
    // change its owner or mode while the gate runs).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _mountVerdicts =
        new(StringComparer.Ordinal);

    // The test seam of the mount's stat (#1220): null in production; a row
    // states the owner and mode of the mount it wants, and the verdict is
    // then read fresh, never cached.
    internal static Func<string, (uint Uid, uint Gid, uint Mode)?>? MountStatRead { get; set; }

    // The reason the tmpfs mount itself cannot carry the ownership argument,
    // or null when it can: read once per process and mount.
    public static string? MountRefusal(string mount)
    {
        ArgumentNullException.ThrowIfNull(mount);

        if (MountStatRead is { } read)
        {
            return JudgeMount(read(mount), UnixIdentity.EffectiveUserId());
        }

        return _mountVerdicts.GetOrAdd(mount, m => ReadMount(m));
    }

    // The mount rule on the facts alone: root or the gate's own user owns
    // it (a sandbox or container gives the user a /tmp of its own), and
    // when any other account can write to it the sticky bit is set, so
    // nobody but its owner can rename or replace the user's entries. A
    // mount the stat cannot answer for is refused.
    internal static string? JudgeMount((uint Uid, uint Gid, uint Mode)? facts, uint ownUid)
    {
        if (facts is not { } read)
        {
            return "cannot be read for its owner and mode, so the gate does not know who can replace entries in it";
        }

        if (read.Uid != ownUid && read.Uid is not 0)
        {
            return $"is owned by the account {read.Uid.ToString(CultureInfo.InvariantCulture)}, neither the gate's user ({ownUid.ToString(CultureInfo.InvariantCulture)}) nor root";
        }

        bool othersCanWrite = (read.Mode & (GroupWriteBit | OtherWriteBit)) is not 0;
        return othersCanWrite && (read.Mode & StickyBit) is 0
            ? "is writable by other accounts and has no sticky bit, so they can rename or replace the entries in it"
            : null;
    }

    private static string? ReadMount(string mount) =>
        Guarded(Check, () => JudgeMount(UnixStat.TryStatWithGroup(mount), UnixIdentity.EffectiveUserId()));

    // A verdict of the gate's one stat read under the read's own guards:
    // a host where the read cannot run, a libc without the export and any
    // other failure of the read are the limitation worded for `check`, a
    // refusal, never an exception out of the check (OwnedDirectoryChain
    // shares them, #1426).
    internal static string? Guarded(string check, Func<string?> verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);

        if (UnixStat.HostLimitation(check) is { } limitation)
        {
            return limitation;
        }

        try
        {
            return verdict();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return UnixStat.MissingExportLimitation(check);
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            return UnixStat.InteropFailureLimitation(check, ex);
        }
    }

    // The reason the entry is refused, or null when the entry is safe.
    public static string? Refusal(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return Guarded(Check, () => Judge(UnixStat.TryStatWithGroup(path), UnixIdentity.EffectiveUserId(), gid => IsPrivateGroup(gid)));
    }

    // The rule on the facts alone (owner, group and mode of the entry), so
    // the callers' tests can state the owner and the group they want.
    internal static string? Judge((uint Uid, uint Gid, uint Mode)? facts, uint ownUid, Func<uint, bool> isOwnPrivateGroup)
    {
        ArgumentNullException.ThrowIfNull(isOwnPrivateGroup);

        if (facts is not { } read)
        {
            return "cannot be read for its owner and mode, so the gate does not know who can write to it";
        }

        if (read.Uid != ownUid && read.Uid is not 0)
        {
            return $"is owned by the account {read.Uid.ToString(CultureInfo.InvariantCulture)}, neither the gate's user ({ownUid.ToString(CultureInfo.InvariantCulture)}) nor root";
        }

        if ((read.Mode & OtherWriteBit) is not 0)
        {
            return "is writable by every account";
        }

        if ((read.Mode & GroupWriteBit) is 0)
        {
            return null;
        }

        return isOwnPrivateGroup(read.Gid)
            ? null
            : "is writable by its group, and the group is not the gate user's own private group";
    }

    // The gid whose group-write bit the rule allows - the user's primary
    // group when it is the user's own private group - or null when there is
    // no such group (every group-writable entry is then refused). The feed
    // contents walk (SandboxBindValidator, #1220) hands it to find.
    public static uint? OwnPrivateGroupId()
    {
        if (UnixIdentity.CurrentUser() is not { } user)
        {
            return null;
        }

        return IsPrivateGroup(user.PrimaryGroupId) ? user.PrimaryGroupId : null;
    }

    private static bool IsPrivateGroup(uint gid)
    {
        if (UnixIdentity.CurrentUser() is not { } user)
        {
            return false;
        }

        return UnixIdentity.GroupById(gid, user.Name) is { } group && UnixIdentity.IsPrivateGroup(user, group);
    }
}
