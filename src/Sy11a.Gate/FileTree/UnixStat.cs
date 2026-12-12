using System.Runtime.InteropServices;

namespace Sy11a.Gate.FileTree;

// The one libc stat read of the gate (#961, #884, #1064, #1044): the
// ownership check of a sandbox program, the link-safe read of an
// untrusted tree (TreeFileRead, through the descriptor reads of
// UnixStat.Descriptors.cs) and the private root's chain check ask the
// same interop — Linux's libc,
// whose `struct stat` carries the owner's uid, the file's group and the
// file's kind and size, none of which the BCL has an API for — so it
// lives here once: the P/Invoke, the struct layouts of the two declared
// architectures, the architecture handling and the reading of the mode's
// kind bits. The callers keep their own questions only —
// SandboxProgramTrust asks about a program's ownership (the uid and the
// mode's write bits), TreeFileRead asks a name inside an open directory
// and an open descriptor for the kind, the size, the link count and the
// device and inode, the lint's chain check asks about the owner,
// the group and the mode of a directory — and word their own refusals:
// the failures of the read itself (a vanished path, an unreadable one)
// are the null answers here, and the failures of a host without a stat
// entry point at all (a libc-less host exports nothing, and a libc
// without `syscall` has neither the plain export nor the kernel's own
// fallback) reach the caller as the exceptions they are, for the
// caller's own fail-closed wording (MissingExportLimitation below words
// that limitation the way HostLimitation words the other two). Every
// other failure of the read is the caller's to refuse as well, and never
// a crash of the gate:
// IsRefusableInteropFailure below tells the caller which failures are
// its own to refuse (the fatal ones keep propagating), and
// InteropFailureLimitation words them the way the two above word
// theirs.
//
// The VARIANTS of the read (#995 item 4): a host whose libc exports no
// plain `stat` or `lstat` fails the import, and every run of the gate on
// such a host refused to work at all (exit 2, the fail-closed
// availability the callers turn into their own limitation). Those hosts
// are the ones whose libc is older than glibc 2.33: the plain names
// `stat`, `lstat` and `fstatat` arrived with 2.33 - the symbols carry
// GLIBC_2.33, and no older node is left for them (measured with dlvsym
// on glibc 2.42) - while an older libc exports none of them: its own
// stat entry points were the compat names `__xstat`, `__lxstat` and
// `__fxstatat` (GLIBC_2.2.5 and GLIBC_2.4), which the header's inline
// wrapper called. RHEL 8 (glibc 2.28), Debian 11 and Ubuntu 20.04
// (glibc 2.31) are such hosts, and the import of the plain export fails
// there with EntryPointNotFoundException.
// The read therefore has a second variant: the kernel's own newfstatat,
// reached through libc's `syscall` - the generic syscall interface every
// Linux libc exports (glibc carries it since GLIBC_2.2.5), so the host
// that lacks the plain export still has the syscall the plain export IS:
// the kernel's newfstatat, SYS_newfstatat 262 on x86-64 and 79 on
// aarch64 (the kernel's own numbers). The kernel fills the buffer with
// the SAME bytes the plain export fills and answers with the same uid,
// gid, mode and size - by construction, since the plain stat IS that
// syscall. The variant is reached only when the plain export is missing
// (the import raises EntryPointNotFoundException); a host whose libc
// exports neither the plain export nor `syscall` still fails the read,
// and the failure reaches the caller as the exception it is, for the
// caller's own fail-closed wording - a platform where no variant works
// refuses, exactly as before.
public static partial class UnixStat
{
    // Whether the read can run on this host at all, checked before any
    // read runs: the libc it reads exists on Linux only, and the struct
    // layouts below are declared for two architectures only. The check
    // is here once for both callers, and the message names the caller's
    // own check — a refusal says who could not read, this method says
    // why. Null when the read can run.
    public static string? HostLimitation(string check)
    {
        ArgumentNullException.ThrowIfNull(check);

        if (!OperatingSystem.IsLinux())
        {
            return $"{check} reads Linux's libc stat, which this operating system does not provide";
        }

        return RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => null,
            Architecture.Arm64 => null,
            _ => $"{check} reads Linux's libc stat, whose struct layout is unknown for the"
                + $" {RuntimeInformation.ProcessArchitecture} architecture",
        };
    }

    // The limitation of a host whose libc exports no stat variant at all:
    // the plain export is missing (glibc older than 2.33 exports no plain
    // `stat`) and the fallback is missing too (it reaches the kernel
    // through libc's `syscall`), and a libc-less host exports nothing.
    // The read raises that failure as the exception it is
    // (DllNotFoundException, EntryPointNotFoundException) and the caller
    // turns it into this wording — the shape of HostLimitation above, so
    // every limitation of the read is worded the same way and no caller
    // has to write its own.
    public static string MissingExportLimitation(string check)
    {
        ArgumentNullException.ThrowIfNull(check);

        return $"{check} reads Linux's libc stat, which this host's libc does not export"
            + " (glibc older than 2.33 exports no plain `stat`, and this host exports no other stat variant)";
    }

    // The limitation of a host whose stat read failed in a way the read
    // itself does not name: the failure is named by its type - never by
    // the message of the exception, whose wording is not the check's own
    // - and the shape is the one of the two limitations above, so every
    // limitation of the read is worded the same way and no caller has
    // to write its own.
    public static string InteropFailureLimitation(string check, Exception failure)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(failure);

        return $"{check} reads Linux's libc stat, and the read failed with {failure.GetType().Name}";
    }

    // Whether the failure of the read is one the caller refuses itself:
    // every exception the read may raise, but not the fatal ones - an
    // out-of-memory, a stack overflow (uncatchable anyway), an access
    // violation, and the corrupted-state exceptions (the SEH kind and
    // the ThreadAbort kind). Those keep propagating: the process is not
    // in a state where a refusal is an answer.
    public static bool IsRefusableInteropFailure(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        return failure is not (OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or System.Threading.ThreadAbortException
            or SEHException);
    }

    // The owner uid, the group gid and the mode bits of one path
    // through the libc stat, which FOLLOWS a link at the final
    // component — the read of the sandbox-program ownership check
    // (#961), whose walks hold the path itself real, and of the private
    // root's chain check (#1064), which asks about the group as well
    // (the umask-002 convention of a group the user alone is in). Null
    // when the stat call itself failed (a vanished path, an unreadable
    // one): the caller refuses on null. The architecture was settled by
    // HostLimitation before the read, so the fall-through arm is
    // unreachable in practice; it still answers null rather than
    // throwing.
    public static (uint Uid, uint Gid, uint Mode)? TryStatWithGroup(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        PathFacts? facts = StatFacts(path, follow: true);
        return facts is { } read ? (read.Uid, read.Gid, read.Mode) : null;
    }

    // The owner uid and the mode bits of one path through the libc
    // stat — the read of the sandbox-program ownership check (#961),
    // the one caller that asks no question about the group. The read
    // itself is the one above, so the interop and the struct layouts
    // stay in one place. Null when the stat call itself failed (a
    // vanished path, an unreadable one): the caller refuses on null.
    public static (uint Uid, uint Mode)? TryStat(string path)
        => TryStatWithGroup(path) is { } facts ? (facts.Uid, facts.Mode) : null;

    // The mode bits and the size of one path through the libc lstat,
    // which does NOT follow a link at the final component. No production
    // read goes through it any more: the link-safe read of the results
    // (#884) moved to the descriptor reads of TreeFileRead (#1044), which
    // close the window between a check by path and an open by path. It
    // stays because the rows pin the plain lstat entry point and its
    // variant with it (UnixStatTests, UnixStatVariantTests: a changed
    // `lstat` entry point fails them, #1041 item 1), and rows read a
    // planted file's kind with it. Null when the lstat call itself failed
    // (a vanished path, an unreadable one). The architecture was
    // settled by HostLimitation before the read, so the fall-through
    // arm is unreachable in practice; it still answers null rather
    // than throwing.
    public static (uint Mode, long Size)? TryLStat(string path)
        => LStatFacts(path) is { } read ? (read.Mode, read.Size) : null;

    // The owner uid of one path through the libc lstat, which does NOT
    // follow a link at the final component (#1219): the owner read of the
    // mirror store (MirrorOwner), so a link swapped in after the store's
    // link check is judged as the link it is, never as the target it
    // names. Null when the lstat call itself failed (a vanished path, an
    // unreadable one): the caller refuses on null.
    public static uint? TryLStatOwner(string path)
        => LStatFacts(path) is { } read ? read.Uid : null;

    // The owner uid and the mode bits of one path through the libc lstat,
    // which does NOT follow a link at the final component: the read of
    // the vacuity sweep (#1120), which deletes only real directories and
    // files that belong to the current user. Null when the lstat call
    // itself failed (a vanished path, an unreadable one): the caller
    // reads null as the missing answer.
    public static (uint Uid, uint Mode)? TryLStatOwnerAndMode(string path)
        => LStatFacts(path) is { } read ? (read.Uid, read.Mode) : null;

    // The hard-link count of one regular file through the libc lstat
    // (#601): a count above one says another name leads to the same
    // bytes. Null when the lstat call itself failed, the architecture
    // has no declared layout, or the path is not a regular file (a
    // directory's count is its subdirectories plus two); the caller
    // decides what a null means.
    public static uint? TryLinkCount(string path)
        => LStatFacts(path) is { } read && IsRegular(read.Mode) ? read.Nlink : null;

    // The kind, the device and the inode of what a path leads to, links
    // followed (stat) - the identity a sandbox plan pins on the roots of
    // the gate's run tree and compares around every sandbox (#1417,
    // SandboxRootPin): bwrap resolves a bind's source the same way. Null
    // when the read itself failed; the caller decides what a null means.
    public static (uint Mode, ulong Device, ulong Inode)? TryStatIdentity(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return StatFacts(path, follow: true) is { } read ? (read.Mode, read.Device, read.Inode) : null;
    }

    // The same identity with the final component's link NOT followed
    // (lstat): a pin that must see a directory swapped for a link as a
    // link (#1441, SandboxRootPin.TakeUnlinked).
    public static (uint Mode, ulong Device, ulong Inode)? TryLStatIdentity(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return StatFacts(path, follow: false) is { } read ? (read.Mode, read.Device, read.Inode) : null;
    }

    // The facts one read of one path gives: the owner uid, the group gid,
    // the mode bits, the size, the hard-link count, and the device and
    // inode that name the file itself (#1041: the descriptor read of
    // TreeFileRead compares them between the check of a name and the
    // descriptor it opened). One shape for every read, so the variants
    // of the read below fill one struct and the callers project the fields
    // they ask about. Internal because the rows of #995 item 4 read the
    // variant's facts through the production declaration below.
    internal readonly record struct PathFacts(uint Uid, uint Gid, uint Mode, long Size, uint Nlink, ulong Device, ulong Inode);

    // The one lstat read of a path: the facts of the path itself, with
    // the link at its final component NOT followed. The four lstat
    // questions above (the mode and size, the owner, the owner and
    // mode, the link count) project their own fields out of this one
    // read, so the interop, the variant and the struct layouts stay
    // in one place and a path is read once per question. A null path
    // is refused here, as the callers refuse it themselves.
    private static PathFacts? LStatFacts(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return StatFacts(path, follow: false);
    }

    // The read of one path in the architecture's own layout: the plain
    // export when the host's libc has one, the kernel's own variant when it
    // has none (the class comment above). The two differ in the flag the
    // variant takes: zero follows the final component's link (the stat),
    // AT_SYMLINK_NOFOLLOW names the link itself (the lstat).
    // The dispatch is a switch expression, the shape HostLimitation above
    // uses: one arm per declared architecture, and the null arm for every
    // other one - the architecture whose layout is unknown answers null
    // rather than throwing, exactly as the two 'if' arms did before.
    private static PathFacts? StatFacts(string path, bool follow)
    {
        return RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => ReadPlain(path, follow, _plainX64, _factsX64),
            Architecture.Arm64 => ReadPlain(path, follow, _plainArm64, _factsArm64),
            _ => null,
        };
    }

    // The VARIANT of the read (#995 item 4), reached directly: the
    // production entry point, the production flags and the production
    // offsets, in the architecture's own layout. The production path runs
    // it when the plain export is missing (the class comment above), and
    // the rows of item 4 run it directly, so that they pin the PRODUCTION
    // declaration: a copy of it in a test pins nothing, and a wrong flag,
    // a wrong offset or a wrong entry point in the production code would
    // not fail such a row. The architecture's dispatch is the one above.
    internal static PathFacts? TryVariant(string path, bool follow)
    {
        ArgumentNullException.ThrowIfNull(path);

        return RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => ReadVariant(path, follow, SysNewfstatatX64, _variantX64, _factsX64),
            Architecture.Arm64 => ReadVariant(path, follow, SysNewfstatatArm64, _variantArm64, _factsArm64),
            _ => null,
        };
    }

    // The plain stat/lstat and the syscall variant, as they are declared per
    // architecture: the one shared read below takes the declaration of the
    // architecture's own struct layout. The plain call follows the final
    // component's link for stat and names the link itself for lstat.
    private delegate int PlainStatCall<T>(string path, bool follow, ref T buffer)
        where T : struct;

    private delegate long SyscallStatCall<T>(long number, int dirfd, string path, ref T buffer, int flags)
        where T : struct;

    // The per-architecture pieces of the two reads, one kind after the
    // other. The x86-64 read: the plain export first, the variant when the
    // host's libc exports none. The variant fills the same struct, so the
    // facts are the ones the plain export gives.
    private static readonly PlainStatCall<UnsafeNativeMethods.StatX64> _plainX64 =
        (path, follow, ref buffer) => follow ? UnsafeNativeMethods.Stat(path, ref buffer) : UnsafeNativeMethods.LStat(path, ref buffer);

    // The arm64 read: the x86-64 one's shape, in the arm64 layout.
    private static readonly PlainStatCall<UnsafeNativeMethods.StatArm64> _plainArm64 =
        (path, follow, ref buffer) => follow ? UnsafeNativeMethods.Stat(path, ref buffer) : UnsafeNativeMethods.LStat(path, ref buffer);

    // The x86-64 variant: the kernel's own newfstatat, reached through
    // libc's syscall - the syscall the plain stat and the plain lstat ARE.
    // The variant's own buffer: the plain read never wrote into it, and the
    // kernel fills the whole struct from its own layout.
    private static readonly SyscallStatCall<UnsafeNativeMethods.StatX64> _variantX64 =
        (number, dirfd, path, ref buffer, flags) => UnsafeNativeMethods.Syscall(number, dirfd, path, ref buffer, flags);

    // The arm64 variant: the x86-64 one's shape, in the arm64 layout.
    private static readonly SyscallStatCall<UnsafeNativeMethods.StatArm64> _variantArm64 =
        (number, dirfd, path, ref buffer, flags) => UnsafeNativeMethods.Syscall(number, dirfd, path, ref buffer, flags);

    // The facts of each layout: the seven fields the read keeps.
    private static readonly Func<UnsafeNativeMethods.StatX64, PathFacts> _factsX64 =
        buffer => new PathFacts(buffer.Uid, buffer.Gid, buffer.Mode, buffer.Size, (uint)buffer.Nlink, buffer.Dev, buffer.Ino);

    private static readonly Func<UnsafeNativeMethods.StatArm64, PathFacts> _factsArm64 =
        buffer => new PathFacts(buffer.Uid, buffer.Gid, buffer.Mode, buffer.Size, buffer.Nlink, buffer.Dev, buffer.Ino);

    // The one shape of the plain read, for every layout.
    private static PathFacts? ReadPlain<T>(string path, bool follow, PlainStatCall<T> stat, Func<T, PathFacts> facts)
        where T : struct
    {
        T buffer = default;
        try
        {
            int result = stat(path, follow, ref buffer);
            return result is 0 ? facts(buffer) : null;
        }
        catch (EntryPointNotFoundException)
        {
            // The host's libc exports no plain stat/lstat: the variant
            // answers, and a host whose libc exports no variant either fails
            // the read for the caller to refuse.
            return TryVariant(path, follow);
        }
    }

    // The one shape of the variant read, for every layout.
    private static PathFacts? ReadVariant<T>(string path, bool follow, long number, SyscallStatCall<T> syscall, Func<T, PathFacts> facts)
        where T : struct
    {
        T variant = default;
        long answer = syscall(number, AtFdcwd, path, ref variant, follow ? 0 : AtSymlinkNoFollow);
        return answer is 0 ? facts(variant) : null;
    }

    // SYS_newfstatat on x86-64: 262, the kernel's own number
    // (arch/x86/entry/syscalls/syscall_64.tbl, and the __NR_newfstatat
    // the kernel's uapi header spells the same way).
    private const long SysNewfstatatX64 = 262;

    // SYS_newfstatat on aarch64: 79, the asm-generic number arm64 keeps
    // (__NR_newfstatat is __NR3264_fstatat, which the asm-generic
    // unistd.h spells 79).
    private const long SysNewfstatatArm64 = 79;

    // AT_FDCWD: the file descriptor that means "resolve the path against the
    // current directory", the way the plain stat resolves it.
    private const int AtFdcwd = -100;

    // AT_SYMLINK_NOFOLLOW: the flag that makes the read name the link itself,
    // the way the plain lstat does.
    private const int AtSymlinkNoFollow = 0x100;

    // Whether the mode names a directory (a link to one is not).
    public static bool IsDirectory(uint mode) => (mode & FileKindMask) is (uint)FileKind.Directory;

    // Whether the mode names a regular file: the one kind the
    // link-safe read of the tree accepts (TreeFileRead, #884, #1044).
    public static bool IsRegular(uint mode) => (mode & FileKindMask) is (uint)FileKind.Regular;

    // What a refusal calls the file's kind: the mode's kind bits named
    // as one of the kernel's S_IFxxx values. A kind this list does not
    // name is "not a regular file" all the same.
    public static string KindWord(uint mode)
    {
        return (mode & FileKindMask) switch
        {
            (uint)FileKind.SymbolicLink => "a symbolic link",
            (uint)FileKind.Fifo => "a FIFO",
            (uint)FileKind.Directory => "a directory",
            (uint)FileKind.Socket => "a socket",
            (uint)FileKind.CharacterDevice => "a character device",
            (uint)FileKind.BlockDevice => "a block device",
            _ => "not a regular file",
        };
    }

    // S_IFMT, the mask of the file-kind bits of st_mode.
    private const uint FileKindMask = 0xF000;

    // The st_mode file kinds, the kernel's S_IFxxx values.
    private enum FileKind : uint
    {
        Fifo = 0x1000,
        CharacterDevice = 0x2000,
        Directory = 0x4000,
        BlockDevice = 0x6000,
        Regular = 0x8000,
        SymbolicLink = 0xA000,
        Socket = 0xC000,
    }

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods;
    // Unsafe, because these signatures take a raw path and a raw buffer,
    // no SafeHandle. The structs live next to the imports they shape.
    private static partial class UnsafeNativeMethods
    {
        // libc's stat — the owner and mode read — and lstat, the same
        // read without following the final component's link, through
        // source-generated marshalling (SYSLIB1054's LibraryImport).
        // The search-path flags (CA5392 demands the attribute, CA5393
        // bans the unsafe values) are System32: libc is a library of
        // the operating system — on Linux the flag leaves the loader
        // its own default search — and System32 is the one value whose
        // directories neither the user nor the repository under check
        // writes; AssemblyDirectory and the user directories CA5393
        // tolerates are exactly the user-writable places the gate's own
        // checks exist to refuse. String marshalling is Utf8 — the
        // encoding the libc string APIs take on Linux (CA2101's
        // demand, answered by the generator's own marshaller, never an
        // ANSI default). SetLastError is false: the failure answer is
        // the nonzero return, and no errno is ever read.
        [LibraryImport("libc", EntryPoint = "stat", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Stat(string path, ref StatX64 buffer);

        [LibraryImport("libc", EntryPoint = "stat", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Stat(string path, ref StatArm64 buffer);

        [LibraryImport("libc", EntryPoint = "lstat", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int LStat(string path, ref StatX64 buffer);

        [LibraryImport("libc", EntryPoint = "lstat", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int LStat(string path, ref StatArm64 buffer);

        // The VARIANT of the read (#995 item 4): libc's `syscall`, the
        // generic syscall interface every Linux libc exports (glibc
        // carries it since GLIBC_2.2.5, and musl with it), reaching the
        // kernel's own newfstatat - the syscall the plain stat and the
        // plain lstat ARE. libc's `fstatat` cannot be the entry point: the
        // plain name arrived with glibc 2.33 (the symbol carries
        // GLIBC_2.33), so the very hosts the variant exists for - RHEL 8
        // (glibc 2.28), Debian 11 and Ubuntu 20.04 (glibc 2.31) - export
        // no such symbol, and importing it there raised
        // EntryPointNotFoundException instead of an answer.
        // The kernel fills the buffer with the SAME bytes the plain export
        // fills - the plain stat IS this syscall, so the kernel's own
        // layout lands in the buffer either way - and the answers are the
        // same uid, gid, mode and size, by construction.
        // The parameters are the C function's own: the syscall number
        // first, then the syscall's own arguments in the kernel's order -
        // (dirfd, path, buffer, flags) - and the buffer comes BEFORE the
        // flags: the kernel's newfstatat takes them in that order, and a
        // swapped pair is a call with a bogus buffer pointer, which fails
        // with EFAULT and answers nothing. The flags are the kernel's own:
        // AT_FDCWD, and AT_SYMLINK_NOFOLLOW for the lstat's shape. The
        // variadic C declaration is imported with its fixed shape: the
        // arguments are integers and a pointer, so they travel in the
        // registers the kernel's calling convention names, and libc's own
        // assembly wrapper moves them to the kernel's registers itself.
        // The answer is zero on success and -1 on failure (libc's
        // wrapper turns the kernel's -errno into -1 and sets errno, which
        // is never read here).
        [LibraryImport("libc", EntryPoint = "syscall", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial long Syscall(long number, int dirfd, string path, ref StatX64 buffer, int flags);

        [LibraryImport("libc", EntryPoint = "syscall", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial long Syscall(long number, int dirfd, string path, ref StatArm64 buffer, int flags);

        // glibc `struct stat` as an x86-64 process sees it: st_dev 8,
        // st_ino 8, st_nlink 8 (the x86-64 order puts the 8-byte nlink
        // BEFORE the mode), st_mode u4 at 24, st_uid u4 at 28, ...
        // st_size 8 at 48 ... — declared FULL-SIZE, 144 bytes, because
        // the native side writes the whole struct and a truncated
        // buffer is a native write past the end into managed memory.
        // Dev, Ino, Nlink, Mode, Uid, Gid and Size are read; every other field is the
        // padding that holds the offsets.
        [StructLayout(LayoutKind.Sequential)]
        internal struct StatX64
        {
            internal ulong Dev; // 0
            internal ulong Ino; // 8
            internal ulong Nlink; // 16
            internal uint Mode; // 24
            internal uint Uid; // 28
            internal uint Gid; // 32
            internal uint Pad0; // 36
            internal ulong Rdev; // 40
            internal long Size; // 48
            internal long Blksize; // 56
            internal long Blocks; // 64
            internal long AtimeSec; // 72
            internal long AtimeNsec; // 80
            internal long MtimeSec; // 88
            internal long MtimeNsec; // 96
            internal long CtimeSec; // 104
            internal long CtimeNsec; // 112
            internal ulong Reserved0; // 120
            internal ulong Reserved1; // 128
            internal ulong Reserved2; // 136; 144 bytes total
        }

        // glibc `struct stat` as an arm64 process sees it: st_dev 8,
        // st_ino 8, st_mode u4 at 16, st_nlink u4 at 20, st_uid u4 at
        // 24, ... — the arm64 ABI puts the 4-byte nlink between the
        // mode and the uid (the kernel's uapi header and glibc's
        // aarch64 struct_stat.h agree on that order; it is not the
        // x86-64 one). The aarch64 glibc/uapi layout is 128 bytes and
        // no published variant ends later; the declared struct is
        // padded beyond that largest layout for safety — the native
        // side writes its own struct, and an oversize buffer is
        // harmless where a truncated one would be an overflow.
        // Only Dev, Ino, Mode, Uid, Gid, Size and Nlink are read; every other field is the
        // padding that holds the offsets.
        [StructLayout(LayoutKind.Sequential)]
        internal struct StatArm64
        {
            internal ulong Dev; // 0
            internal ulong Ino; // 8
            internal uint Mode; // 16
            internal uint Nlink; // 20
            internal uint Uid; // 24
            internal uint Gid; // 28
            internal ulong Rdev; // 32
            internal ulong Pad1; // 40
            internal long Size; // 48
            internal int Blksize; // 56
            internal int Pad2; // 60
            internal int Blocks; // 64
            internal int Pad3; // 68
            internal long AtimeSec; // 72
            internal long AtimeNsec; // 80
            internal long MtimeSec; // 88
            internal long MtimeNsec; // 96
            internal long CtimeSec; // 104
            internal long CtimeNsec; // 112
            internal ulong Reserved0; // 120
            internal ulong Reserved1; // 128; the declared 136 pads past the 128-byte aarch64 layout
        }
    }
}
