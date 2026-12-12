using System.Runtime.InteropServices;
using System.Text;

namespace Sy11a.Gate.FileTree;

// One open file descriptor of the host's libc, the handle of the link-safe
// read of the tree (#1041, TreeFileRead): the read walks the way to a file
// one directory descriptor at a time — openat with O_NOFOLLOW below the
// root — so a name that is checked is the name that is opened, and the
// file itself is opened with O_NOFOLLOW and O_NONBLOCK, so a link swapped
// in after the check is refused by the kernel (ELOOP) and a FIFO swapped
// in never blocks the open.
//
// Why libc and not the BCL: File.OpenHandle and FileStream open by path
// with neither O_NOFOLLOW nor O_NONBLOCK, so the open follows a link at
// the final component and blocks on a FIFO — the two attacks the read
// exists to refuse — and the BCL has no openat at all. The descriptor is
// a SafeHandle of its own and not a SafeFileHandle: the gate's FileTree
// layer is allowed the host's System.* namespaces only (architecture.yaml,
// GateFileTree), and the reads below need nothing of a FileStream.
//
// The descriptor is Linux's: the flag values below are the Linux kernel's
// (the x86-64 and the arm64 values differ for O_DIRECTORY and O_NOFOLLOW,
// the two declared architectures of UnixStat), and the caller checks
// UnixStat.HostLimitation before any descriptor is opened. The errno
// numbers are the asm-generic ones both architectures share.
internal sealed partial class UnixDescriptor : SafeHandle
{
    // ENOENT: the name is not there.
    internal const int NoEntry = 2;

    // EINTR: a call a signal interrupted, retried.
    internal const int Interrupted = 4;

    // EAGAIN / EWOULDBLOCK: the non-blocking lock is held by another
    // process.
    internal const int WouldBlock = 11;

    // EACCES: search permission is denied on a directory of the way, or
    // the access itself is (#1419: the pin's followed read of a link names
    // it, UnixStat.IsUnfollowableErrno).
    internal const int PermissionDenied = 13;

    // EEXIST: the name a directory was to be made at is taken.
    internal const int AlreadyExists = 17;

    // ENOTDIR: a segment of the way is not a directory — or, for an open
    // with O_DIRECTORY and O_NOFOLLOW, a symbolic link (Linux answers
    // ENOTDIR there, not ELOOP; the read tells the two apart by an lstat).
    internal const int NotDirectory = 20;

    // ELOOP: O_NOFOLLOW met a symbolic link at the final component.
    internal const int TooManyLinks = 40;

    // EROFS: the directory lies on a read-only file system.
    internal const int ReadOnlyFileSystem = 30;

    // W_OK, and faccessat's AT_EACCESS (the effective ids, the ones the
    // gate's sandboxed children run as) and AT_EMPTY_PATH (the check is of
    // the directory the descriptor holds, not of a name in it) - the
    // asm-generic values both declared architectures share.
    private const int WriteAccess = 2;

    private const int EffectiveIdsEmptyPath = 0x200 | 0x1000;

    // struct statvfs of the two declared (64-bit, little-endian)
    // architectures (both little-endian, the byte order BitConverter
    // reads): eight 8-byte counters, f_fsid, then f_flag at byte 72;
    // the buffer is larger than the struct (112 bytes) so a libc that adds
    // a field at the end never writes past it. ST_RDONLY is bit 0.
    private const int StatVfsBufferSize = 256;

    private const int StatVfsFlagOffset = 72;

    private const ulong MountReadOnlyFlag = 1;

    // O_RDONLY | O_CLOEXEC: every descriptor of the read is read-only and
    // never leaks into a child the gate starts.
    private const int ReadOnlyCloseOnExec = 0x80000;

    // O_PATH: a descriptor that names the directory for the *at calls
    // and fstat only - no entry of it is read through it - so the open
    // asks for search permission on the way and none on the directory
    // itself: a search-only (0711) ancestor of a directory to be made is
    // walked. The value is the asm-generic 0x200000, which x86-64 and
    // arm64 both keep (arm64's uapi fcntl.h does not redefine it).
    private const int PathOnly = 0x200000;

    // O_NONBLOCK: the open of a FIFO returns at once instead of waiting
    // for a writer (the read refuses the FIFO by its kind afterwards).
    private const int NonBlocking = 0x800;

    // O_NOCTTY: a terminal device swapped in never becomes the gate's
    // controlling terminal.
    private const int NoControllingTerminal = 0x100;

    // LOCK_SH | LOCK_NB: the shared, non-blocking advisory lock the BCL's
    // FileShare.Read open takes on Unix — the read keeps honouring a
    // writer that holds the file exclusively (FileShare.None), the way
    // the FileStream it replaces did.
    private const int SharedLockNoWait = 1 | 4;

    // The descriptor libc answered; -1 is the failed open.
    public UnixDescriptor()
        : base(invalidHandleValue: -1, ownsHandle: true)
    {
    }

    // The descriptor of an open's answer. libc's open answers with a
    // 32-bit int — the descriptor, or -1 — and the answer is read as the
    // int it is: a SafeHandle as the import's own answer would read the
    // whole pointer-sized register, whose upper half the C ABI leaves
    // undefined when the answer is -1 (the kernel's wrapper writes only
    // the low one; a libc update that zero-extends it lands -1 as
    // 0xFFFFFFFF, which is not the invalid handle, and the failed open
    // reads as a descriptor that never was — the next *at call on it
    // answers EBADF, #1552). The int, widened sign-extended, lands -1
    // as the invalid handle the base names and every descriptor as
    // itself; the widening makes no call of its own, so the errno the
    // stub saved stays the one the open set when the wrappers read it.
    internal static UnixDescriptor OfOpen(int answer)
    {
        UnixDescriptor descriptor = new();
        descriptor.SetHandle(answer);
        return descriptor;
    }

    public override bool IsInvalid => handle < 0;

    // O_DIRECTORY and O_NOFOLLOW, the two flags whose values differ
    // between the declared architectures: x86-64 has the asm-generic
    // 0x10000 and 0x20000, arm64 its own 0x4000 and 0x8000 (the
    // kernel's arch/arm64/include/uapi/asm/fcntl.h).
    private static int DirectoryFlag => RuntimeInformation.ProcessArchitecture is Architecture.Arm64 ? 0x4000 : 0x10000;

    private static int NoFollowFlag => RuntimeInformation.ProcessArchitecture is Architecture.Arm64 ? 0x8000 : 0x20000;

    // The anchor of a walk: the directory the caller names, opened by
    // its path and FOLLOWING links on it — the part of the way at and
    // above the root is the caller's choice (TreeLinkWalk's rule).
    internal static UnixDescriptor OpenAnchor(string path, out int errno)
    {
        UnixDescriptor descriptor = OfOpen(UnsafeNativeMethods.OpenAt(AtFdcwd, path, ReadOnlyCloseOnExec | DirectoryFlag, 0));
        errno = descriptor.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return descriptor;
    }

    // The anchor of a walk that only makes and opens names (mkdirat,
    // openat, fstat) and reads no entry: OpenAnchor's open with O_PATH,
    // so the directory needs no read permission, search on the way only.
    internal static UnixDescriptor OpenWalkAnchor(string path, out int errno)
    {
        UnixDescriptor descriptor = OfOpen(UnsafeNativeMethods.OpenAt(AtFdcwd, path, ReadOnlyCloseOnExec | PathOnly | DirectoryFlag, 0));
        errno = descriptor.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return descriptor;
    }

    // One directory below the anchor: O_DIRECTORY and O_NOFOLLOW, so a
    // link at the name is refused by the kernel (ENOTDIR on Linux) and
    // never followed. The name is one component of the way: a name with
    // a '/' (the kernel would walk it, following links on it), an empty
    // name, "." or ".." throws ArgumentException.
    internal static UnixDescriptor OpenDirectoryAt(UnixDescriptor directory, string name, out int errno)
    {
        ArgumentNullException.ThrowIfNull(name);

        return OpenDirectoryAt(directory, Terminated(name), out errno);
    }

    // The same open by the raw bytes of the name, NUL-terminated (#1246
    // m6): a name read from the kernel is bytes, not text, and a name
    // that is not UTF-8 reaches the kernel as the bytes it is.
    internal static UnixDescriptor OpenDirectoryAt(UnixDescriptor directory, ReadOnlySpan<byte> name, out int errno)
        => OpenComponentAt(directory, name, ReadOnlyCloseOnExec | DirectoryFlag | NoFollowFlag, out errno);

    // OpenDirectoryAt's open with O_PATH, for the walk OpenWalkAnchor
    // starts: the directory is held for the *at calls and fstat, needs no
    // read permission, and a link at the name is refused the same way.
    internal static UnixDescriptor OpenWalkDirectoryAt(UnixDescriptor directory, string name, out int errno)
    {
        ArgumentNullException.ThrowIfNull(name);

        return OpenComponentAt(directory, Terminated(name), ReadOnlyCloseOnExec | PathOnly | DirectoryFlag | NoFollowFlag, out errno);
    }

    private static UnixDescriptor OpenComponentAt(UnixDescriptor directory, ReadOnlySpan<byte> name, int flags, out int errno)
    {
        RequireComponent(name);
        UnixDescriptor descriptor = OfOpen(UnsafeNativeMethods.OpenAt(directory, name, flags, 0));
        errno = descriptor.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return descriptor;
    }

    // A name of one component, NUL-terminated: no '/' and no NUL before
    // the terminating one, not empty, not "." or "..". A '/' would have
    // the kernel walk the name - following any link on the way, which
    // O_NOFOLLOW guards at the final component only - so the *at calls
    // here take one component and throw on anything else.
    internal static void RequireComponent(ReadOnlySpan<byte> name)
    {
        RequireTerminated(name);
        ReadOnlySpan<byte> component = name[..^1];
        if (!component.IsEmpty && component.IndexOfAny((byte)'/', (byte)0) < 0 && !component.SequenceEqual("."u8) && !component.SequenceEqual(".."u8))
        {
            return;
        }

        throw new ArgumentException("a name of a directory descriptor's *at call is one component: not empty, no '/', not \".\" or \"..\"", nameof(name));
    }

    // The bytes the kernel is handed for a name held as a string: its
    // UTF-8 bytes and the terminating NUL - the bytes the UTF-8 string
    // marshalling of the imports writes for it.
    internal static byte[] Terminated(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        byte[] bytes = new byte[Encoding.UTF8.GetByteCount(name) + 1];
        _ = Encoding.UTF8.GetBytes(name, bytes);
        return bytes;
    }

    // A raw name ends with the NUL the kernel reads up to: a name without
    // it would let the kernel read past the caller's bytes.
    internal static void RequireTerminated(ReadOnlySpan<byte> name)
    {
        if (!name.IsEmpty && name[^1] is 0)
        {
            return;
        }

        throw new ArgumentException("a raw name ends with its terminating NUL", nameof(name));
    }

    // The file itself: O_NOFOLLOW (a link is ELOOP, never followed),
    // O_NONBLOCK (a FIFO never blocks the open) and O_NOCTTY.
    internal static UnixDescriptor OpenFileAt(UnixDescriptor directory, string name, out int errno)
    {
        UnixDescriptor descriptor = OfOpen(UnsafeNativeMethods.OpenAt(
            directory, name, ReadOnlyCloseOnExec | NoFollowFlag | NonBlocking | NoControllingTerminal, 0));
        errno = descriptor.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return descriptor;
    }

    // A directory made at `name` inside the open `directory` (mkdirat):
    // the kernel makes the name in the directory the descriptor holds, so
    // no link on the way to it is followed, and a link standing at the
    // name itself is EEXIST, never followed either. That holds for one
    // component only: a name with a '/' (or an empty name, "." or "..")
    // throws ArgumentException. The mode is masked by the umask as any
    // mkdir's is. Zero when it was made, the errno otherwise.
    internal static int MakeDirectoryAt(UnixDescriptor directory, string name, uint mode)
    {
        ArgumentNullException.ThrowIfNull(name);

        byte[] component = Terminated(name);
        RequireComponent(component);
        return UnsafeNativeMethods.MkdirAt(directory, component, mode) is 0 ? 0 : Marshal.GetLastPInvokeError();
    }

    // Whether the gate's effective account may write the directory the
    // descriptor holds (#1447): the kernel's own answer (faccessat2 with
    // AT_EMPTY_PATH and AT_EACCESS on the held descriptor, so the mode,
    // the groups, the ACLs, a read-only mount and root's override all
    // count, and no link is followed). Zero when it may, the errno
    // otherwise: EACCES or EROFS is a "no", anything else a check that did
    // not answer.
    internal int AccessWrite()
        => UnsafeNativeMethods.FAccessAt(this, string.Empty, WriteAccess, EffectiveIdsEmptyPath) is 0 ? 0 : Marshal.GetLastPInvokeError();

    // Whether the directory the descriptor holds lies on a read-only mount
    // (#1447): fstatvfs's ST_RDONLY - a read-only bind stays read-only
    // inside the sandbox's --dev-bind / /, so even its owner cannot chmod
    // it there (EROFS). Zero with the answer, or the errno of a failed
    // read (the answer is then false and must not be used).
    internal int ReadOnlyMount(out bool readOnly)
    {
        byte[] buffer = new byte[StatVfsBufferSize];
        if (UnsafeNativeMethods.FStatVfs(this, ref buffer[0]) is not 0)
        {
            readOnly = false;
            return Marshal.GetLastPInvokeError();
        }

        readOnly = (BitConverter.ToUInt64(buffer, StatVfsFlagOffset) & MountReadOnlyFlag) is not 0;
        return 0;
    }

    // The shared advisory lock of the open; zero when it is held, the
    // errno otherwise.
    internal int TryLockShared()
        => UnsafeNativeMethods.Flock(this, SharedLockNoWait) is 0 ? 0 : Marshal.GetLastPInvokeError();

    // Up to `count` bytes at `fileOffset`, into `buffer` at `offset`: the
    // count of bytes read (zero at the end of the file), or -1 with the
    // errno. An interrupted call is retried. The kernel writes straight
    // into the caller's buffer (the element at `offset`, passed by
    // reference and pinned by the marshaller): no second buffer, so a
    // read at the largest bound never holds the bytes twice.
    internal int ReadAt(byte[] buffer, int offset, int count, long fileOffset, out int errno)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - offset);

        while (true)
        {
            nint read = UnsafeNativeMethods.PRead(this, ref buffer[offset], (nuint)count, fileOffset);
            if (read >= 0)
            {
                errno = 0;
                return (int)read;
            }

            errno = Marshal.GetLastPInvokeError();
            if (errno is not Interrupted)
            {
                return -1;
            }
        }
    }

    protected override bool ReleaseHandle() => UnsafeNativeMethods.Close((int)handle) is 0;

    // AT_FDCWD: the anchor's path resolves against the current directory,
    // the way a plain open resolves it.
    private const int AtFdcwd = -100;

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods. The
    // attributes are UnixStat's (the class comment there): libc through
    // source-generated marshalling, the System32 search-path flag, UTF-8
    // paths. SetLastError is true: the read tells a gone file (ENOENT,
    // ENOTDIR) from a refused one by the errno (#1041 item 3).
    private static partial class UnsafeNativeMethods
    {
        // libc's openat. The C declaration is variadic (the mode follows
        // the flags only for O_CREAT and O_TMPFILE, which the read never
        // passes): it is imported with the fixed four-argument shape, the
        // integers travelling in the registers the calling convention
        // names on both declared architectures — the shape UnixStat's
        // `syscall` import has. The answer is the int the C ABI defines
        // — a descriptor, or -1 — and not a SafeHandle: the import of a
        // SafeHandle answer reads the whole pointer-sized register, and
        // the ABI leaves its upper half undefined when the answer is -1
        // (#1552: a libc update that zero-extends it made the failed
        // open read as a descriptor that never was). OfOpen wraps the
        // int into the descriptor the base's invalid handle names.
        [LibraryImport("libc", EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int OpenAt(int directory, string path, int flags, uint mode);

        [LibraryImport("libc", EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int OpenAt(UnixDescriptor directory, string path, int flags, uint mode);

        // The same openat by the raw bytes of the name, NUL-terminated:
        // the span is pinned and handed over as the pointer it is.
        [LibraryImport("libc", EntryPoint = "openat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int OpenAt(UnixDescriptor directory, ReadOnlySpan<byte> path, int flags, uint mode);

        // mkdirat by the raw bytes of the name, NUL-terminated, the bytes
        // the component check read.
        [LibraryImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int MkdirAt(UnixDescriptor directory, ReadOnlySpan<byte> path, uint mode);

        [LibraryImport("libc", EntryPoint = "faccessat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int FAccessAt(UnixDescriptor directory, string path, int mode, int flags);

        // libc's fstatvfs into the caller's buffer (passed by reference to
        // its first byte and pinned by the marshaller).
        [LibraryImport("libc", EntryPoint = "fstatvfs", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int FStatVfs(UnixDescriptor descriptor, ref byte buffer);

        [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Flock(UnixDescriptor descriptor, int operation);

        [LibraryImport("libc", EntryPoint = "pread", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial nint PRead(UnixDescriptor descriptor, ref byte buffer, nuint count, long offset);

        [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Close(int descriptor);
    }
}
