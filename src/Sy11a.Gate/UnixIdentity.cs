using System.Runtime.InteropServices;

namespace Sy11a.Gate;

// The libc reads behind the private root's chain check (#1064): the
// identity of the gate's own user and the members of a group. The BCL
// has no API for the members of a group, so the reads go through libc:
// a `getpwuid` for the user's name and primary group, a `getgrgid` for
// the group's name and its member list.
//
// The stat read of the chain is NOT here: the gate's own one
// (Sy11a.Gate.FileTree.UnixStat) answers the owner, the group and the
// mode of a path, and the interop, the struct layouts and the
// architecture handling live there (#1074, item 2). This class reads
// the identity alone, so the libc stat is declared once in the gate.
//
// The house shape is the gate's own stat read: the imports live in a
// holder class whose name ends with NativeMethods, they are declared
// with the source-generated marshalling (LibraryImport), the search
// path is System32 (libc is a library of the operating system, and
// System32 is the one value whose directories neither the user nor the
// repository under check writes) and the string marshalling is UTF-8
// (the encoding the libc string APIs take on Linux).
//
// The passwd and the group entries have the same layout on every LP64
// host, so one set of offsets answers both.
//
// The answers are copied out at once: `getpwuid` and `getgrgid` hand back a
// pointer into a static buffer of the C library, which the next call of the
// same function overwrites, so the fields are read before anything else runs.
internal static partial class UnixIdentity
{
    // The gate's own user: the effective uid (the account the gate runs as),
    // the user's name and the user's primary group id.
    internal readonly record struct UserIdentity(uint Uid, string Name, uint PrimaryGroupId);

    // The group of a gid: its name and whether it lists a member other than
    // the gate's own user. The list of the members is the one of the group
    // entry (gr_mem): the users the group names besides the one whose
    // primary group it is. The user's own name in that list adds nobody
    // (#1220): `admin:x:1000:admin` is still admin's private group.
    //
    // Residual (documented, not read): another passwd account whose
    // PRIMARY gid is this gid is a member gr_mem does not show. Finding it
    // takes a scan of every passwd entry (getpwent), whose answer on a
    // directory-service host (LDAP, SSSD) is the enumeration the service
    // allows, not the truth; the convention the exception serves (pam_umask
    // usergroups) never gives a second account the user's own gid.
    internal readonly record struct GroupIdentity(uint Gid, string Name, bool HasMembers);

    // The offsets of the fields the gate reads in the C library's entries (the
    // LP64 layout both share): the name at 0, the gid at 20 in the passwd
    // entry, the name at 0 and the member list at 24 in the group entry. The
    // uid of the passwd entry is not read: the gate's own uid comes from
    // geteuid, and the group id of the group entry is the one asked for.
    private const int PasswdNameOffset = 0;
    private const int PasswdGidOffset = 20;
    private const int GroupNameOffset = 0;
    private const int GroupMembersOffset = 24;

    // The gate's own user, read once per process (the identity of the user
    // the gate runs as does not change while the gate runs). Null when the
    // host has no libc answer for it.
    private static UserIdentity? _user;
    private static readonly Lock _userLock = new();

    // The lock of the C library's static buffers: `getpwuid` and `getgrgid`
    // answer a pointer into a buffer of their own, which the next call of the
    // same function overwrites. The reads of the fields happen under this
    // lock, so a second thread cannot overwrite the entry between the call
    // and the read.
    private static readonly Lock _libcLock = new();

    // The gate's own user: the effective uid, the user's name and the user's
    // primary group id. Null on Windows (there is no libc there) and on a
    // host whose passwd entry the C library cannot answer.
    public static UserIdentity? CurrentUser()
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        lock (_userLock)
        {
            return _user ??= ReadUser();
        }
    }

    // The gate's own uid: the effective uid of the process (the account the
    // gate runs as). The read needs no passwd entry, so it answers even on a
    // host whose user has none.
    public static uint EffectiveUserId()
    {
        if (OperatingSystem.IsWindows())
        {
            return 0;
        }

        return UnsafeNativeMethods.GetEuid();
    }

    // The group of a gid: its name and whether it lists a member other than
    // `ownName` (the gate's own user's name). Null when the C library
    // answers no group for that gid.
    public static GroupIdentity? GroupById(uint gid, string ownName)
    {
        ArgumentNullException.ThrowIfNull(ownName);

        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        lock (_libcLock)
        {
            nint entry = UnsafeNativeMethods.GetGrGid(gid);
            if (entry == nint.Zero)
            {
                return null;
            }

            string? name = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(entry, GroupNameOffset));
            nint members = Marshal.ReadIntPtr(entry, GroupMembersOffset);
            return new GroupIdentity(gid, name ?? string.Empty, HasMemberOtherThan(members, ownName));
        }
    }

    // True when the group is the gate's user's own private group: the group id
    // is the user's primary group, the group's name is the user's name and the
    // group lists no member of its own. This is the umask-002 convention of
    // Debian and Ubuntu (pam_umask usergroups): the user's own group, the
    // group may write, and nobody else is in it.
    public static bool IsPrivateGroup(UserIdentity user, GroupIdentity group)
    {
        return group.Gid == user.PrimaryGroupId
            && string.Equals(group.Name, user.Name, StringComparison.Ordinal)
            && !group.HasMembers;
    }

    // The gate's own user, read out of the C library's passwd entry.
    private static UserIdentity? ReadUser()
    {
        uint uid = EffectiveUserId();
        lock (_libcLock)
        {
            nint entry = UnsafeNativeMethods.GetPwUid(uid);
            if (entry == nint.Zero)
            {
                return null;
            }

            string? name = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(entry, PasswdNameOffset));
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            uint gid = unchecked((uint)Marshal.ReadInt32(entry, PasswdGidOffset));
            return new UserIdentity(uid, name, gid);
        }
    }

    // Whether the group's member list names anybody but `ownName`: the list
    // is a NULL-terminated array of names, and a group that lists no member,
    // or only its own user, is the private group of its primary user
    // (#1220). A name that cannot be read is somebody else. The walk is
    // bounded: a group with more entries than the bound is a group with
    // members all the same.
    internal static bool HasMemberOtherThan(nint members, string ownName)
    {
        if (members == nint.Zero)
        {
            return false;
        }

        for (int i = 0; i < 64; i++)
        {
            nint entry = Marshal.ReadIntPtr(members, i * nint.Size);
            if (entry == nint.Zero)
            {
                return false;
            }

            if (!string.Equals(Marshal.PtrToStringUTF8(entry), ownName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return true;
    }

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods;
    // Unsafe, because these signatures take a raw path and a raw buffer, no
    // SafeHandle. The structs live next to the imports they shape.
    private static partial class UnsafeNativeMethods
    {
        // The passwd and the group reads of the user's identity, through
        // source-generated marshalling (SYSLIB1054's LibraryImport). The
        // search-path flags (CA5392 demands the attribute, CA5393 bans the
        // unsafe values) are System32: libc is a library of the operating
        // system - on Linux the flag leaves the loader its own default
        // search - and System32 is the one value whose directories neither
        // the user nor the repository under check writes. String marshalling
        // is Utf8 - the encoding the libc string APIs take on Linux (CA2101's
        // demand, answered by the generator's own marshaller, never an ANSI
        // default). SetLastError is false: the failure answer is the nonzero
        // return, and no errno is ever read. The stat read is the gate's own
        // (Sy11a.Gate.FileTree.UnixStat), not one of these imports: the libc
        // stat is declared once, in the gate.
        //
        // The user's own entry and the group's own entry: the passwd entry of
        // the effective uid and the group entry of a gid. Both answer a
        // pointer into a static buffer of the C library, which the next call
        // of the same function overwrites - the caller copies the fields out
        // at once.
        [LibraryImport("libc", EntryPoint = "geteuid", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial uint GetEuid();

        [LibraryImport("libc", EntryPoint = "getpwuid", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial nint GetPwUid(uint uid);

        [LibraryImport("libc", EntryPoint = "getgrgid", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial nint GetGrGid(uint gid);
    }
}
