using System.Runtime.InteropServices;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Deps.Mirror;

// The one owner read of the mirror (#824): the store's directory is
// the trust anchor for every mirror pair, so not only its write bits but
// its owner must be the reading process's own — a shared XDG_CACHE_HOME
// lets another account own a 0755 directory there and plant a pair the
// store would read as present and fresh. The BCL has no API for a file's
// owner, so the read goes through the operating system's libc. On Linux
// it is the gate's own stat read (UnixStat, #1042): ONE copy of the
// interop — the plain export, the kernel's newfstatat through libc's
// `syscall` on a glibc older than 2.33 that exports no plain `stat`, and
// the struct layouts of the two declared architectures — and the process
// side is the gate's geteuid read (RootUserAdvisory). macOS keeps the one
// import of its own below: on arm64 libSystem's plain `lstat` is the
// 64-bit-inode read, on x86_64 it is the legacy 32-bit-inode layout and
// the 64-bit one is the `lstat$INODE64` export (the SDK headers pick it
// through an asm label), so the architecture picks the entry point
// (MacEntryPointFor) and an architecture with no declared one reads nothing.
// One struct for both of its 64-bit architectures,
// declared FULL-SIZE (the native side writes the whole struct, and a
// truncated buffer is a native write past the end into managed memory)
// with the source-generated marshalling (SYSLIB1054's LibraryImport).
// Only st_uid is read, and through the no-follow read (lstat, #1219): the
// owner is the final component's own, so a link swapped in after
// DirectoryDistrust's link check answers the link's owner, never the
// target's. EVERY failure of the read itself — a vanished
// path, a host with no stat export of either kind, an interop failure of
// any other type (the fatal ones keep propagating), an operating system
// or architecture no declared layout names — answers null, and the
// caller's null is a refusal: the store fails closed, it never trusts a
// directory it could not judge.
internal static partial class MirrorOwner
{
    // The owner uid of one path and the effective uid of this process
    // beside it — the comparison the store's wording names. Null when the
    // read could not answer.
    public static (uint Owner, uint Process)? TryOwner(string path)
        => TryOwner(path, candidate => OwnerUid(candidate), () => RootUserAdvisory.EffectiveUserId());

    // The judgement behind TryOwner with its two reads handed in, so a
    // row can make a read fail in every way a host can: the failure of
    // either read is the null answer, whatever its type, except the
    // fatal ones (UnixStat.IsRefusableInteropFailure).
    internal static (uint Owner, uint Process)? TryOwner(string path, Func<string, uint?> ownerOf, Func<uint> processOf)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(ownerOf);
        ArgumentNullException.ThrowIfNull(processOf);

        try
        {
            uint? owner = ownerOf(path);
            return owner is null ? null : (owner.Value, processOf());
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            return null;
        }
    }

    // The owner uid of the path alone. macOS first, with its own import;
    // Linux goes through the gate's stat read, which answers null for a
    // failed read and for an architecture it declares no layout for — and
    // anything else answers null rather than guessing a layout. The guard
    // is inverted, so the null ends the branch (RCS1208).
    private static uint? OwnerUid(string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            UnsafeNativeMethods.StatMac buffer = default;
            return MacLStat(path, ref buffer, RuntimeInformation.ProcessArchitecture) is 0 ? buffer.Uid : null;
        }

        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        return UnixStat.TryLStatOwner(path);
    }

    // The two libSystem entry points of the owner read; the P/Invoke attributes below name these constants.
    internal const string MacPlainEntryPoint = "lstat";
    internal const string MacInode64EntryPoint = "lstat$INODE64";

    // The entry point that reads the 64-bit-inode struct on an architecture: x86_64 only through
    // `lstat$INODE64`, arm64 through the plain `lstat`, any other architecture through none (null).
    internal static string? MacEntryPointFor(Architecture architecture)
    {
        return architecture switch
        {
            Architecture.X64 => MacInode64EntryPoint,
            Architecture.Arm64 => MacPlainEntryPoint,
            _ => null,
        };
    }

    // A failing answer (-1) for an architecture with no entry point, so the caller's null is the refusal.
    private static int MacLStat(string path, ref UnsafeNativeMethods.StatMac buffer, Architecture architecture)
    {
        return MacEntryPointFor(architecture) switch
        {
            MacInode64EntryPoint => UnsafeNativeMethods.LStatInode64(path, ref buffer),
            MacPlainEntryPoint => UnsafeNativeMethods.LStat(path, ref buffer),
            _ => -1,
        };
    }

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods;
    // Unsafe, because these signatures take a raw path and a raw buffer,
    // no SafeHandle. The structs live next to the imports they shape.
    private static partial class UnsafeNativeMethods
    {
        // libSystem's lstat — the macOS owner read, of the final
        // component itself (#1219). The search-path flags (CA5392 demands the
        // attribute, CA5393 bans the unsafe values) are System32: libc is
        // a library of the operating system — on Unix the flag leaves the
        // loader its own default search — and System32 is the one value
        // whose directories neither the user nor the repository under
        // check writes. String marshalling is Utf8 — the encoding the
        // libc string APIs take on Unix (CA2101's demand, answered by the
        // generator's own marshaller, never an ANSI default). SetLastError
        // is false: the failure answer is the nonzero return, and no errno
        // is ever read.
        [LibraryImport("libc", EntryPoint = MacPlainEntryPoint, SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int LStat(string path, ref StatMac buffer);

        // The x86_64 spelling of the same read: the 64-bit-inode export. A libSystem without it raises
        // EntryPointNotFoundException, which TryOwner answers as null: the read fails closed.
        [LibraryImport("libc", EntryPoint = MacInode64EntryPoint, SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int LStatInode64(string path, ref StatMac buffer);

        // macOS `struct stat` (the 64-bit-inode layout: arm64's plain
        // `lstat`, x86_64's `lstat$INODE64`): st_dev u4 at 0, st_mode u2 at 4,
        // st_nlink u2 at 6, st_ino u8 at 8, st_uid u4 at 16, then four
        // 16-byte timespecs and the rest. One layout for both of the
        // operating system's 64-bit architectures (LP64), 144 bytes. Only
        // Uid is read.
        [StructLayout(LayoutKind.Sequential)]
        internal struct StatMac
        {
            internal uint Dev; // 0
            internal ushort Mode; // 4
            internal ushort Nlink; // 6
            internal ulong Ino; // 8
            internal uint Uid; // 16
            internal uint Gid; // 20
            internal int Rdev; // 24
            internal uint Pad0; // 28
            internal long AtimeSec; // 32
            internal long AtimeNsec; // 40
            internal long MtimeSec; // 48
            internal long MtimeNsec; // 56
            internal long CtimeSec; // 64
            internal long CtimeNsec; // 72
            internal long BirthSec; // 80
            internal long BirthNsec; // 88
            internal long Size; // 96
            internal long Blocks; // 104
            internal int Blksize; // 112
            internal uint Flags; // 116
            internal uint Gen; // 120
            internal int Lspare; // 124
            internal long Qspare0; // 128
            internal long Qspare1; // 136; 144 bytes total
        }
    }
}
