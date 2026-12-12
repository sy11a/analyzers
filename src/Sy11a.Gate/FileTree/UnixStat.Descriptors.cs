using System.Runtime.InteropServices;

namespace Sy11a.Gate.FileTree;

// The descriptor reads of the gate's one stat read (#1041): the facts of
// a name inside an open directory without following a link at it (the
// fstatat of the link-safe read of the tree, TreeFileRead), and the facts
// of an open descriptor (its fstat). Both are the kernel's newfstatat,
// reached through libc's `syscall` - the variant of the class comment
// (#995 item 4), which every Linux libc exports, so no glibc version is
// asked for: the name read takes the directory descriptor and
// AT_SYMLINK_NOFOLLOW, the descriptor read takes the descriptor, an empty
// path and AT_EMPTY_PATH. The struct layouts and the facts are the ones
// of the path reads, so a field is read at one offset everywhere.
//
// Unlike the path reads, these keep the errno of a failed call
// (SetLastError): the link-safe read answers "gone" only for ENOENT and
// ENOTDIR, and refuses every other failure (#1041 item 3).
public static partial class UnixStat
{
    // AT_EMPTY_PATH: the read names the descriptor itself.
    private const int AtEmptyPath = 0x1000;

    // Whether the mode names a symbolic link: the kind the link-safe read
    // refuses as a link, not as "not a regular file".
    internal static bool IsSymbolicLink(uint mode) => (mode & FileKindMask) is (uint)FileKind.SymbolicLink;

    // The facts of `name` inside the open `directory`, the link at the
    // name itself and never its target. Null with the errno when the read
    // failed; the architecture was settled by HostLimitation before, so
    // the fall-through arm answers null with no errno.
    internal static PathFacts? TryStatAt(UnixDescriptor directory, string name, out int errno)
    {
        ArgumentNullException.ThrowIfNull(name);

        return TryStatAt(directory, UnixDescriptor.Terminated(name), out errno);
    }

    // The same read by the raw bytes of the name, NUL-terminated (#1246
    // m6): a name read from the kernel reaches it as the bytes it is,
    // UTF-8 or not.
    internal static PathFacts? TryStatAt(UnixDescriptor directory, ReadOnlySpan<byte> name, out int errno)
    {
        ArgumentNullException.ThrowIfNull(directory);
        UnixDescriptor.RequireTerminated(name);

        return ReadAt(directory, name, AtSymlinkNoFollow, out errno);
    }

    // The facts of the open descriptor itself: the file the open reached,
    // whatever its name says by now.
    internal static PathFacts? TryStatDescriptor(UnixDescriptor descriptor, out int errno)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        return ReadAt(descriptor, "\0"u8, AtEmptyPath, out errno);
    }

    // The facts of `path` itself - the link at its last component, never
    // its target - with the errno of a failed read (#1421): the parent is
    // opened by its spelling (O_PATH, OpenWalkAnchor, links on the way
    // followed: the caller walks the components in order and has judged
    // them) and the last component is read inside it (TryStatAt,
    // AT_SYMLINK_NOFOLLOW). A failed open of the parent answers its own
    // errno. Unlike the path reads above, a failure here is never a bare
    // null: the caller can tell a missing name (ENOENT) from one it may
    // not inspect (EACCES, ENAMETOOLONG, ELOOP, ...) and refuse the
    // latter. The root itself is read through its own descriptor.
    // Path.GetFullPath below folds `.` and `..` LEXICALLY, not as the
    // kernel would walk them through a link: a spelling with such a
    // segment is read as the folded path, which differs from the kernel's
    // answer when a component before the `..` is a link. A caller that
    // needs the kernel's walk hands in a spelling without such segments.
    internal static PathFacts? TryLStatKeepingErrno(string path, out int errno)
        => ReadKeepingErrno(path, AtSymlinkNoFollow, out errno);

    // The mode of `path` itself (TryLStatKeepingErrno: the link at its last
    // component, never its target), with the errno of a failed read, for a
    // caller outside this assembly (#1419: the repository pin of Sy11a.Arch
    // lists an entry only when the read answers, drops it only when the
    // errno is a gone one, IsGoneErrno, and refuses the pin otherwise; the
    // File.Exists it used read an EACCES as gone). The caller checks
    // HostLimitation first.
    public static uint? TryLStatModeKeepingErrno(string path, out int errno)
        => TryLStatKeepingErrno(path, out errno) is { } facts ? facts.Mode : null;

    // TryStatIdentity's facts - what the path leads to, links followed - read
    // the way TryLStatKeepingErrno reads (the parent by its spelling, the last
    // component inside it, here with its link followed) and keeping the errno
    // of a failed read (#1419: the pin's fingerprint answers "gone" only for
    // IsGoneErrno, an EACCES on the way is unreadable, which refuses the pin
    // instead of pinning an absence). The caller checks HostLimitation first.
    public static (uint Mode, ulong Device, ulong Inode)? TryStatIdentityKeepingErrno(string path, out int errno)
        => ReadKeepingErrno(path, flags: 0, out errno) is { } facts ? (facts.Mode, facts.Device, facts.Inode) : null;

    // Whether the errno of a failed read is the one "gone" answer (#1041
    // item 3, #1419): ENOENT, the name is not there, or ENOTDIR, a file
    // stands where a directory of the way should be. Every other errno
    // (EACCES, ELOOP, ENAMETOOLONG, EIO, ... and 0, a read that never ran)
    // is a read that failed, never an absence.
    public static bool IsGoneErrno(int errno) => errno is UnixDescriptor.NoEntry or UnixDescriptor.NotDirectory;

    // Whether the errno of a failed FOLLOWED read of a name that is itself
    // a link is one the link's own state decides (#1419 review minor 4):
    // ELOOP, the chain of links loops or runs past the kernel's bound, or
    // EACCES, the target sits under a directory the process cannot search.
    // The pin records such a link's followed side as a kind of its own
    // instead of refusing it; any other errno stays a read that failed.
    public static bool IsUnfollowableErrno(int errno) => errno is UnixDescriptor.TooManyLinks or UnixDescriptor.PermissionDenied;

    // The one errno-keeping read by path of TryLStatKeepingErrno and
    // TryStatIdentityKeepingErrno: `flags` is AT_SYMLINK_NOFOLLOW for the
    // link itself, 0 to follow it.
    private static PathFacts? ReadKeepingErrno(string path, int flags, out int errno)
    {
        ArgumentNullException.ThrowIfNull(path);

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string name = Path.GetFileName(full);
        string parent = Path.GetDirectoryName(full) is { Length: > 0 } directory ? directory : full;
        using UnixDescriptor anchor = UnixDescriptor.OpenWalkAnchor(parent, out errno);
        if (anchor.IsInvalid)
        {
            return null;
        }

        return name.Length is 0
            ? TryStatDescriptor(anchor, out errno)
            : ReadAt(anchor, UnixDescriptor.Terminated(name), flags, out errno);
    }

    // The dispatch is the path read's: one arm per declared architecture,
    // and the null arm (no errno) for every other one.
    private static PathFacts? ReadAt(UnixDescriptor descriptor, ReadOnlySpan<byte> name, int flags, out int errno)
    {
        errno = 0;
        PathFacts? facts = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => ReadAtX64(descriptor, name, flags),
            Architecture.Arm64 => ReadAtArm64(descriptor, name, flags),
            _ => null,
        };
        if (facts is null && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64)
        {
            errno = Marshal.GetLastPInvokeError();
        }

        return facts;
    }

    private static PathFacts? ReadAtX64(UnixDescriptor descriptor, ReadOnlySpan<byte> name, int flags)
    {
        UnsafeNativeMethods.StatX64 buffer = default;
        return UnsafeNativeMethods.SyscallAt(SysNewfstatatX64, descriptor, name, ref buffer, flags) is 0 ? _factsX64(buffer) : null;
    }

    private static PathFacts? ReadAtArm64(UnixDescriptor descriptor, ReadOnlySpan<byte> name, int flags)
    {
        UnsafeNativeMethods.StatArm64 buffer = default;
        return UnsafeNativeMethods.SyscallAt(SysNewfstatatArm64, descriptor, name, ref buffer, flags) is 0 ? _factsArm64(buffer) : null;
    }

    private static partial class UnsafeNativeMethods
    {
        // The variant's `syscall` import with a directory descriptor and
        // the errno kept (the comment above the path variant names the
        // argument order and the variadic shape). A separate name, for
        // the path variant's import keeps SetLastError false. The name
        // is the raw bytes, NUL-terminated (#1246 m6): the string form
        // above hands over its UTF-8 bytes, the bytes the UTF-8 string
        // marshalling wrote before.
        [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial long SyscallAt(long number, UnixDescriptor directory, ReadOnlySpan<byte> path, ref StatX64 buffer, int flags);

        [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial long SyscallAt(long number, UnixDescriptor directory, ReadOnlySpan<byte> path, ref StatArm64 buffer, int flags);
    }
}
