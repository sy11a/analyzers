using System.Runtime.InteropServices;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The files a planted run leaves that the BCL cannot make: a FIFO (libc's mkfifo), a second name of a file (libc's
/// link), a directory whose name is not UTF-8 (libc's mkdir and rmdir on raw bytes) and a file system mounted into a tree
/// (libc's mount, privileged only). A host without the export skips the row.
/// </summary>
internal static partial class SpecialFiles
{
    // rw-r--r--, octal 644: C# has no octal literal, and a decimal 0644 is octal 1204 (sticky, owner write-only), a FIFO
    // its own owner cannot open for reading.
    private const uint OwnerReadWriteOthersRead = 0x1A4;

    // rwx------, octal 700.
    private const uint OwnerAll = 0x1C0;

    /// <summary>
    /// Makes a FIFO at <paramref name="path"/>.
    /// </summary>
    public static void Fifo(string path)
    {
        try
        {
            Assert.Equal(0, UnsafeNativeMethods.MkFifo(path, OwnerReadWriteOthersRead));
        }
        catch (DllNotFoundException ex)
        {
            Assert.Skip("mkfifo is not available here: " + ex.Message);
        }
        catch (EntryPointNotFoundException ex)
        {
            Assert.Skip("mkfifo is not available here: " + ex.Message);
        }
    }

    /// <summary>
    /// Gives the file at <paramref name="existing"/> the second name <paramref name="secondName"/>.
    /// </summary>
    public static void HardLink(string existing, string secondName)
    {
        try
        {
            Assert.Equal(0, UnsafeNativeMethods.Link(existing, secondName));
        }
        catch (DllNotFoundException ex)
        {
            Assert.Skip("link is not available here: " + ex.Message);
        }
        catch (EntryPointNotFoundException ex)
        {
            Assert.Skip("link is not available here: " + ex.Message);
        }
    }

    /// <summary>
    /// Makes a directory at the raw path bytes <paramref name="path"/>, which need not be UTF-8 (a name the BCL cannot
    /// spell); the terminating NUL is added here.
    /// </summary>
    public static void RawDirectory(byte[] path)
    {
        try
        {
            Assert.Equal(0, UnsafeNativeMethods.MkDir([.. path, 0], OwnerAll));
        }
        catch (DllNotFoundException ex)
        {
            Assert.Skip("mkdir is not available here: " + ex.Message);
        }
        catch (EntryPointNotFoundException ex)
        {
            Assert.Skip("mkdir is not available here: " + ex.Message);
        }
    }

    /// <summary>
    /// Removes the empty directory at the raw path bytes <paramref name="path"/> that <see cref="RawDirectory"/> made.
    /// </summary>
    public static void RemoveRawDirectory(byte[] path) => Assert.Equal(0, UnsafeNativeMethods.RmDir([.. path, 0]));

    /// <summary>
    /// Mounts a fresh tmpfs at the directory <paramref name="path"/> (libc's mount). Only a privileged process can: the
    /// caller skips elsewhere, and a host that refuses the mount all the same (no mount capability) skips the row too.
    /// </summary>
    public static void Tmpfs(string path)
    {
        try
        {
            if (UnsafeNativeMethods.Mount("tmpfs", path, "tmpfs", 0, 0) is not 0)
            {
                Assert.Skip("mount is refused here");
            }
        }
        catch (DllNotFoundException ex)
        {
            Assert.Skip("mount is not available here: " + ex.Message);
        }
        catch (EntryPointNotFoundException ex)
        {
            Assert.Skip("mount is not available here: " + ex.Message);
        }
    }

    /// <summary>
    /// Detaches the file system <see cref="Tmpfs"/> mounted at <paramref name="path"/> (libc's umount2, MNT_DETACH). Never
    /// asserts: it is the cleanup of a row.
    /// </summary>
    public static void Unmount(string path) => _ = UnsafeNativeMethods.Umount2(path, MountDetach);

    // MNT_DETACH: the mount goes at once, the files a descriptor still holds with it.
    private const int MountDetach = 2;

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods.
    private static partial class UnsafeNativeMethods
    {
        [LibraryImport("libc", EntryPoint = "mkfifo", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int MkFifo(string path, uint mode);

        [LibraryImport("libc", EntryPoint = "link", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Link(string existing, string secondName);

        [LibraryImport("libc", EntryPoint = "mkdir", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int MkDir([In] byte[] path, uint mode);

        [LibraryImport("libc", EntryPoint = "rmdir", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int RmDir([In] byte[] path);

        [LibraryImport("libc", EntryPoint = "mount", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Mount(string source, string target, string fileSystemType, nuint flags, nint data);

        [LibraryImport("libc", EntryPoint = "umount2", SetLastError = false, StringMarshalling = StringMarshalling.Utf8)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Umount2(string target, int flags);
    }
}
