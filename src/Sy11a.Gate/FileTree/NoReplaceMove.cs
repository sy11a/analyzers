using System.Runtime.InteropServices;

namespace Sy11a.Gate.FileTree;

// The no-replace move of TreeReportFile's refuse-to-clobber mode
// (`sy11a-arch init`, #880): the fresh temp file is moved onto the target
// only if nothing stands there, and a target planted while the run was
// drafting is refused, never replaced (PR #1038 delta nit 3, #1044).
//
// Why not File.Move(source, target, overwrite: false): on Unix the BCL
// moves without replace by link() and unlink(), and where link() is not
// supported (EPERM, ENOTSUP, EXDEV, EMLINK, ENOSYS: a file system without
// hard links) it falls back to "does the target exist? no: rename()" —
// a check then an act, and rename() replaces whatever a live attacker
// planted in between. The move below has no such fallback:
//
// 1. Linux's renameat2 with RENAME_NOREPLACE: one atomic call that fails
//    with EEXIST when the target stands — a file, a directory, a FIFO, a
//    dangling link alike — and moves otherwise. It is reached through
//    libc's `syscall` (glibc exports a `renameat2` wrapper only since
//    2.28, and the gate's stat read already reaches the kernel this way,
//    UnixStat's class comment), with the kernel's own numbers.
// 2. A kernel or a file system without RENAME_NOREPLACE (EINVAL, ENOSYS,
//    EOPNOTSUPP): link() and then unlink() of the source, the BCL's own
//    first step — link() is atomic and fails with EEXIST on a target that
//    stands.
// 3. A file system with neither: the move is REFUSED, fail closed. The
//    check-then-rename window cannot be closed with a call that does not
//    exist there, so the no-replace write does not happen on such a
//    file system; the refusal names why.
//
// Off Linux (Windows: MoveFileEx without MOVEFILE_REPLACE_EXISTING is
// atomic; macOS and the other Unixes: the BCL's link-or-check-then-rename
// above) the BCL's move stays: renamex_np and the like are not declared
// here, and the gate's sandboxed runs are Linux's. The residual window on
// a non-Linux Unix without hard links is the BCL's and is named here.
internal static partial class NoReplaceMove
{
    // The kernel's numbers: SYS_renameat2 is 316 on x86-64
    // (arch/x86/entry/syscalls/syscall_64.tbl) and 276 in the asm-generic
    // table arm64 keeps.
    private const long SysRenameat2X64 = 316;

    private const long SysRenameat2Arm64 = 276;

    // AT_FDCWD and RENAME_NOREPLACE.
    private const int AtFdcwd = -100;

    private const uint RenameNoReplace = 1;

    // The errno values the move tells apart (asm-generic, both declared
    // architectures).
    private const int NotPermitted = 1;

    private const int Exists = 17;

    private const int CrossDevice = 18;

    private const int TooManyHardLinks = 31;

    private const int Invalid = 22;

    private const int NotImplemented = 38;

    private const int NotSupported = 95;

    // Not an errno: LinkThenUnlink's answer of a link that went through
    // whose temp name could not be removed.
    internal const int TempNameStays = -1;

    // The refusal of a target that stands, of a file system that supports
    // no atomic no-replace move, or of a move that failed otherwise; null
    // when the source now stands at the target.
    internal static TreeWriteRefusal? Move(string source, string target)
    {
        if (!OperatingSystem.IsLinux() || UnixStat.HostLimitation("the no-replace move") is not null)
        {
            return MoveByRuntime(source, target);
        }

        int errno = Rename(source, target);
        return MoveAfterRename(errno, source, target);
    }

    // The dispatch of a failed renameat2 by its errno, on the seam the
    // rows can reach: each answer is worded by the call that gave it —
    // renameat2's own failures (an EPERM of a seccomp profile, say) are
    // its own and never "no hard link", for link() was never tried; only
    // the three answers of a kernel or file system without
    // RENAME_NOREPLACE go on to the link fallback. The seam exists
    // because no file system of a test run answers EINVAL, ENOSYS or
    // EOPNOTSUPP to a renameat2, so the dispatch cannot be planted any
    // other way; internal, as AnswerRename and AnswerLink below.
    internal static TreeWriteRefusal? MoveAfterRename(int errno, string source, string target)
    {
        return errno is Invalid or NotImplemented or NotSupported
            ? AnswerLink(LinkThenUnlink(source, target), target)
            : AnswerRename(errno, target);
    }

    // The answer of renameat2 by its errno. Internal, as AnswerLink, so the
    // rows pin every arm: the failures cannot be planted on the file
    // systems a test run has.
    internal static TreeWriteRefusal? AnswerRename(int errno, string target)
    {
        return errno switch
        {
            0 => null,
            Exists => TreeWriteMessages.Exists(target),
            _ => TreeWriteMessages.Write($"the no-replace rename onto {target} failed: {Marshal.GetPInvokeErrorMessage(errno)}"),
        };
    }

    // The answer of the link fallback by its errno. Its own "not here"
    // answers (the ones the BCL reads as "link() is not supported" before
    // it falls back to the check-then-rename) are the refusal of a file
    // system with no atomic no-replace move at all, and TempNameStays is
    // a report that stands but whose temp name could not be removed.
    internal static TreeWriteRefusal? AnswerLink(int errno, string target)
    {
        return errno switch
        {
            0 => null,
            Exists => TreeWriteMessages.Exists(target),
            TempNameStays => TreeWriteMessages.Write(
                $"the report was linked to {target}, but its temporary name beside it could not be removed"),
            Invalid or NotImplemented or NotSupported or NotPermitted or CrossDevice or TooManyHardLinks => TreeWriteMessages.Write(
                $"the file system of {target} supports neither an atomic no-replace rename nor a hard link,"
                + " so the no-replace write refuses rather than check the target and then rename onto it"),
            _ => TreeWriteMessages.Write($"the hard link onto {target} failed: {Marshal.GetPInvokeErrorMessage(errno)}"),
        };
    }

    // renameat2(AT_FDCWD, source, AT_FDCWD, target, RENAME_NOREPLACE):
    // zero, or the errno.
    private static int Rename(string source, string target)
    {
        long number = RuntimeInformation.ProcessArchitecture is Architecture.Arm64 ? SysRenameat2Arm64 : SysRenameat2X64;
        return UnsafeNativeMethods.Renameat2(number, AtFdcwd, source, AtFdcwd, target, RenameNoReplace) is 0
            ? 0
            : Marshal.GetLastPInvokeError();
    }

    // link(source, target), then unlink(source): zero, the errno of the
    // link, or TempNameStays when the link went through but the source —
    // the temp name, now a second name of the report — could not be
    // removed: that answer is a refusal, and the caller removes the temp
    // name on it (TreeReportFile's cleanup of a refused write), so no
    // second name of the report is left behind silently.
    // Internal, as MoveByRuntime below, so the rows run the fallbacks on a
    // host where renameat2 never needs them.
    internal static int LinkThenUnlink(string source, string target)
    {
        if (UnsafeNativeMethods.Link(source, target) is not 0)
        {
            return Marshal.GetLastPInvokeError();
        }

        try
        {
            File.Delete(source);
        }
        catch (IOException)
        {
            return TempNameStays;
        }
        catch (UnauthorizedAccessException)
        {
            return TempNameStays;
        }

        return 0;
    }

    // The BCL's move without replace, off Linux. The two EEXIST codes of
    // Windows, and the target still standing at the path the move refused
    // on the other Unixes, are the "already exists" refusal (the BCL
    // words that refusal in its own text, with no Win32 code, on Unix).
    internal static TreeWriteRefusal? MoveByRuntime(string source, string target)
    {
        try
        {
            File.Move(source, target, overwrite: false);
            return null;
        }
        catch (IOException ex) when ((uint)ex.HResult is 0x80070050u or 0x800700B7u || File.Exists(target))
        {
            return TreeWriteMessages.Exists(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return TreeWriteMessages.Write(ex.Message);
        }
    }

    // CA1060's holder; the attributes are UnixStat's (its class comment).
    // SetLastError is true: the move tells a standing target from an
    // unsupported call by the errno.
    private static partial class UnsafeNativeMethods
    {
        // libc's `syscall` with renameat2's own five arguments in the
        // kernel's order (olddirfd, oldpath, newdirfd, newpath, flags).
        [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial long Renameat2(long number, int sourceDirectory, string source, int targetDirectory, string target, uint flags);

        [LibraryImport("libc", EntryPoint = "link", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Link(string source, string target);
    }
}
