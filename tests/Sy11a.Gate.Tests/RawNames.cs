using System.Runtime.InteropServices;
using System.Text;

namespace Sy11a.Gate.Tests;

/// <summary>
/// Files and directories whose names the BCL cannot spell (bytes that are not UTF-8): made through libc's own
/// <c>creat</c> and <c>mkdir</c> on raw path bytes, the test-side twin of the delete's byte-span imports. A host without
/// the export skips the row.
/// </summary>
internal static partial class RawNames
{
    // rw-------, octal 600.
    private const uint OwnerReadWrite = 0x180;

    // rwx------, octal 700.
    private const uint OwnerAll = 0x1C0;

    /// <summary>
    /// The raw path bytes of <paramref name="directory"/>, a slash, and the raw name <paramref name="name"/>.
    /// </summary>
    public static byte[] Under(string directory, params byte[] name) => [.. Encoding.UTF8.GetBytes(directory), (byte)'/', .. name];

    /// <summary>
    /// Makes an empty file at the raw path bytes <paramref name="path"/>; the terminating NUL is added here.
    /// </summary>
    public static void MakeFile(byte[] path)
    {
        int descriptor = Call(() => UnsafeNativeMethods.Creat([.. path, 0], OwnerReadWrite), "creat");
        Assert.True(descriptor >= 0, "creat failed");
        Assert.Equal(0, UnsafeNativeMethods.Close(descriptor));
    }

    /// <summary>
    /// Makes a directory at the raw path bytes <paramref name="path"/>; the terminating NUL is added here.
    /// </summary>
    public static void MakeDirectory(byte[] path) => Assert.Equal(0, Call(() => UnsafeNativeMethods.MkDir([.. path, 0], OwnerAll), "mkdir"));

    /// <summary>
    /// Whether anything stands at the raw path bytes <paramref name="path"/> (a link is not followed).
    /// </summary>
    public static bool Exists(byte[] path) => UnsafeNativeMethods.FAccessAt(AtFdcwd, [.. path, 0], 0, AtSymlinkNoFollow) is 0;

    /// <summary>
    /// Removes what a failed row left at the raw path bytes: the file, or the empty directory. Never asserts.
    /// </summary>
    public static void TryRemove(byte[] path)
    {
        _ = UnsafeNativeMethods.Unlink([.. path, 0]);
        _ = UnsafeNativeMethods.RmDir([.. path, 0]);
    }

    private const int AtFdcwd = -100;

    private const int AtSymlinkNoFollow = 0x100;

    private static int Call(Func<int> call, string name)
    {
        try
        {
            return call();
        }
        catch (DllNotFoundException ex)
        {
            Assert.Skip(name + " is not available here: " + ex.Message);
            throw;
        }
        catch (EntryPointNotFoundException ex)
        {
            Assert.Skip(name + " is not available here: " + ex.Message);
            throw;
        }
    }

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods.
    private static partial class UnsafeNativeMethods
    {
        [LibraryImport("libc", EntryPoint = "creat", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Creat([In] byte[] path, uint mode);

        [LibraryImport("libc", EntryPoint = "close", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Close(int descriptor);

        [LibraryImport("libc", EntryPoint = "mkdir", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int MkDir([In] byte[] path, uint mode);

        [LibraryImport("libc", EntryPoint = "faccessat", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int FAccessAt(int directory, [In] byte[] path, int mode, int flags);

        [LibraryImport("libc", EntryPoint = "unlink", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Unlink([In] byte[] path);

        [LibraryImport("libc", EntryPoint = "rmdir", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int RmDir([In] byte[] path);
    }
}
