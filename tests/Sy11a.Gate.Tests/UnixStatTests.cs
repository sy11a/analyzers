using System.Runtime.InteropServices;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The gate's one stat read (#884, #961): the lstat, which names a file's kind without following it, and the stat,
/// which follows the link and names the kind of the file behind it. Real file system; the read is Linux's libc, so
/// the rows skip elsewhere.
/// </summary>
public sealed partial class UnixStatTests
{
    // The two reads of one path: the lstat answers the link itself and the stat answers the file the link names, so
    // the caller that must not follow a link asks the lstat and the caller that asks about a program asks the stat.
    // A path that is not there is the null answer of both reads — never a throw, and never a kind.
    [Fact]
    public void ALstatNamesTheLinkItselfAndAStatNamesTheFileBehindIt()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the read is Linux's libc stat");
        using TempDirectory root = new();
        string target = root.WriteFile("target.txt", "content");
        string link = root.Combine("link.txt");
        TestLinks.FileLink(link, target);

        (uint Mode, long Size)? linkStat = UnixStat.TryLStat(link);
        _ = Assert.NotNull(linkStat);
        Assert.Equal("a symbolic link", UnixStat.KindWord(linkStat.Value.Mode));
        Assert.False(UnixStat.IsRegular(linkStat.Value.Mode));

        (uint Uid, uint Mode)? followed = UnixStat.TryStat(link);
        _ = Assert.NotNull(followed);
        Assert.True(UnixStat.IsRegular(followed.Value.Mode));

        (uint Uid, uint Mode)? plain = UnixStat.TryStat(target);
        _ = Assert.NotNull(plain);
        Assert.True(UnixStat.IsRegular(plain.Value.Mode));

        // The word is a refusal's wording: it names the kinds a refusal calls out, and the one kind the read accepts
        // is none of them.
        Assert.Equal("not a regular file", UnixStat.KindWord(plain.Value.Mode));

        Assert.Null(UnixStat.TryLStat(root.Combine("missing.txt")));
        Assert.Null(UnixStat.TryStat(root.Combine("missing.txt")));
    }

    // The FIFO a run can leave in a results directory: a named pipe of the host, made through libc's mkfifo — the
    // kind a plain read would block on forever, and a kind the word names. Off Linux, or on a libc without the
    // export, the row skips.
    [Fact]
    public void AFifoIsNamedAsAFifoAndIsNotARegularFile()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a FIFO is a Linux named pipe, made here with libc's mkfifo");
        using TempDirectory root = new();
        string fifo = root.Combine("pipe");
        MakeFifo(fifo);

        (uint Mode, long Size)? stat = UnixStat.TryLStat(fifo);
        _ = Assert.NotNull(stat);
        Assert.Equal("a FIFO", UnixStat.KindWord(stat.Value.Mode));
        Assert.False(UnixStat.IsRegular(stat.Value.Mode));
    }

    // The socket a run can leave in a results directory: a Unix domain socket of the host, made by libc's socket and
    // bind to a path, the same on-disk kind a results read has to name beside the FIFO.
    [Fact]
    public void ASocketIsNamedAsASocketAndIsNotARegularFile()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a Unix domain socket is Linux behaviour");
        using TempDirectory root = new();
        string socket = root.Combine("run-socket");
        MakeSocket(socket);

        (uint Mode, long Size)? stat = UnixStat.TryLStat(socket);
        _ = Assert.NotNull(stat);
        Assert.Equal("a socket", UnixStat.KindWord(stat.Value.Mode));
        Assert.False(UnixStat.IsRegular(stat.Value.Mode));
    }

    // The character device a host names /dev/null, read the way a results file is read: the word names a character
    // device, and no device is a regular file.
    [Fact]
    public void ACharacterDeviceIsNamedAsACharacterDeviceAndIsNotARegularFile()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the device kinds are the kernel's S_IFxxx words");
        (uint Mode, long Size)? stat = UnixStat.TryLStat("/dev/null");
        _ = Assert.NotNull(stat);
        Assert.Equal("a character device", UnixStat.KindWord(stat.Value.Mode));
        Assert.False(UnixStat.IsRegular(stat.Value.Mode));
    }

    // S_IFBLK, the st_mode kind bits of a block device: no host is guaranteed a block device file to read, so the
    // block device word is driven through the pure word, which reads the mode's kind bits alone.
    private const uint BlockDeviceKind = 0x6000;

    [Fact]
    public void ABlockDeviceWordNamesABlockDeviceAndNotARegularFile()
    {
        Assert.Equal("a block device", UnixStat.KindWord(BlockDeviceKind));
        Assert.False(UnixStat.IsRegular(BlockDeviceKind));
    }

    // The maintainer's ruling on #1035 (option 2): the rows above cover the reachable arms, while the non-Linux
    // refusal, the arms of the other architectures and the libc-variance catches stay cold on purpose as the
    // portability contract (the #827 Windows-only precedent).

    // A FIFO the way a run leaves one: libc's mkfifo (SpecialFiles, shared with the link-safe read's rows).
    private static void MakeFifo(string path) => SpecialFiles.Fifo(path);

    // A Unix domain socket the way the host makes one: libc's socket and bind, in the shape of the FIFO row's import
    // (UnixStat's own lstat); the BCL's socket API is banned in the small tier (R-023). Off Linux, or on a host whose
    // libc answers no socket call, the row skips.
    private static void MakeSocket(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a Unix domain socket is Linux behaviour");
        Assert.SkipUnless(BitConverter.IsLittleEndian, "the socket address family is written in the host's byte order");
        Assert.SkipWhen(path.Length >= 100, "the socket path is too long for the host's socket address");

        byte[] pathBytes = System.Text.Encoding.UTF8.GetBytes(path);
        byte[] address = new byte[2 + pathBytes.Length + 1];
        address[0] = 1; // AF_UNIX, the family in the host's byte order
        pathBytes.CopyTo(address, 2);
        int descriptor = UnsafeNativeMethods.Socket(AfUnix, SockStream, 0);
        try
        {
            Assert.True(descriptor >= 0, "libc's socket did not answer");
            Assert.Equal(0, UnsafeNativeMethods.Bind(descriptor, address, address.Length));
        }
        finally
        {
            _ = UnsafeNativeMethods.Close(descriptor);
        }
    }

    private const int AfUnix = 1;

    private const int SockStream = 1;

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods; the imports of the socket row,
    // in the shape of the production one (UnixStat's lstat).
    private static partial class UnsafeNativeMethods
    {
        // The socket row's three calls: the descriptor, the bind that leaves
        // the socket file on disk at the path, and the close — the file
        // outlives the descriptor, the way a run's socket does.
        [LibraryImport("libc", EntryPoint = "socket", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Socket(int domain, int type, int protocol);

        [LibraryImport("libc", EntryPoint = "bind", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Bind(int descriptor, [In] byte[] address, int addressLength);

        [LibraryImport("libc", EntryPoint = "close", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Close(int descriptor);
    }
}
