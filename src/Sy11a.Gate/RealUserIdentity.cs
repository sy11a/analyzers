using System.Runtime.InteropServices;

namespace Sy11a.Gate;

// #1438 (b): the host user's REAL uid and gid, the ids a restore sandbox
// maps back inside pasta's user namespace (bwrap --unshare-user --uid
// --gid, BuildSandboxArguments): pasta's namespace maps the user to root,
// and the restore must see the owner of $HOME and of the repository as
// itself, the way it does under the plain bwrap sandbox. The reads follow
// the house shape of the gate's libc reads (RootUserAdvisory, UnixStat):
// source-generated marshalling, the System32 search-path flag (libc is a
// library of the operating system), no errno read - getuid and getgid
// cannot fail. Linux only: the sandbox exists nowhere else.
internal static partial class RealUserIdentity
{
    public static uint UserId() => UnsafeNativeMethods.GetUid();

    public static uint GroupId() => UnsafeNativeMethods.GetGid();

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods.
    private static partial class UnsafeNativeMethods
    {
        [LibraryImport("libc", EntryPoint = "getuid", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial uint GetUid();

        [LibraryImport("libc", EntryPoint = "getgid", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial uint GetGid();
    }
}
