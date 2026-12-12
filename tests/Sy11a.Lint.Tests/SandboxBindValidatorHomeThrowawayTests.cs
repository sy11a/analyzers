using System.Diagnostics;
using System.Net.Sockets;
using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The $HOME rule of the sandbox bind check (decision 0009 as amended 2026-10-28, #962): the restore sandbox's throwaway
/// paths are validated the way every other bind is - the components below $HOME down to the path must be link-free, because
/// bwrap resolves a bind's destination on the host - and the DECISION-NAMED seed sources, the entries the seed may copy, must
/// hold no Unix socket, FIFO or device, because the seed copy would carry it into the writable layer the restore sees. The
/// type walk is scoped to those seed sources, not to the whole real tree: a stray socket in a big ~/.nuget/packages refuses no
/// run whose seed never reads it (#962, the Opus final round). Linux only, like the other rows of this check: the type walk is
/// the trusted /usr/bin/find.
/// </summary>
public sealed class SandboxBindValidatorHomeThrowawayTests : IDisposable
{
    private readonly string _root = Path.Combine("/tmp", "sy11a-bindhome-" + Guid.NewGuid().ToString("N"));

    private readonly string _home;

    private readonly List<Socket> _sockets = [];

    public SandboxBindValidatorHomeThrowawayTests()
    {
        _ = Directory.CreateDirectory(_root);
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
    }

    public void Dispose()
    {
        foreach (Socket socket in _sockets)
        {
            socket.Dispose();
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void AHomePathThatIsALink_IsRefused()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        string candidate = Path.Combine(_home, ".nuget");
        _ = Directory.CreateSymbolicLink(candidate, target);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(
            () => SandboxBindValidator.ValidateHomeThrowawayPath(candidate, _home));

        Assert.Contains(candidate, ex.Message, StringComparison.Ordinal);
        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
    }

    // The link is on a component below $HOME, not on the path itself: the mount would land outside $HOME all the same.
    [Fact]
    public void ALinkOnAComponentBelowTheHome_IsRefused()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        _ = Directory.CreateSymbolicLink(Path.Combine(_home, ".local"), target);
        string candidate = Path.Combine(_home, ".local", "share", "NuGet");

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(
            () => SandboxBindValidator.ValidateHomeThrowawayPath(candidate, _home));

        Assert.Contains(candidate, ex.Message, StringComparison.Ordinal);
        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASeedSourceHoldingAListeningUnixSocket_IsRefused()
    {
        RequireLinux();
        string candidate = Directory.CreateDirectory(Path.Combine(_home, ".dotnet")).FullName;
        Listen(Path.Combine(candidate, "peer.sock"));

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(
            () => SandboxBindValidator.ValidateHomeSeedSources([candidate]));

        Assert.Contains(candidate, ex.Message, StringComparison.Ordinal);
        Assert.Contains("Unix socket", ex.Message, StringComparison.Ordinal);
    }

    // .NET has no managed way to create a FIFO, so the row uses mkfifo.
    [Fact]
    public void ASeedSourceHoldingAFifo_IsRefused()
    {
        RequireLinux();
        string candidate = Directory.CreateDirectory(Path.Combine(_home, ".dotnet")).FullName;
        MakeFifo(Path.Combine(candidate, "pipe"));

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(
            () => SandboxBindValidator.ValidateHomeSeedSources([candidate]));

        Assert.Contains(candidate, ex.Message, StringComparison.Ordinal);
        Assert.Contains("FIFO", ex.Message, StringComparison.Ordinal);
    }

    // The device shares the type walk with the socket and the FIFO; creating one needs CAP_MKNOD, so the row skips where the
    // host does not allow it.
    [Fact]
    public void ASeedSourceHoldingADevice_IsRefused()
    {
        RequireLinux();
        string candidate = Directory.CreateDirectory(Path.Combine(_home, ".dotnet")).FullName;
        string device = Path.Combine(candidate, "dev");
        if (!MakeDevice(device))
        {
            Assert.Skip("this host does not allow creating a device node.");
        }

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(
            () => SandboxBindValidator.ValidateHomeSeedSources([candidate]));

        Assert.Contains(candidate, ex.Message, StringComparison.Ordinal);
        Assert.Contains("device", ex.Message, StringComparison.Ordinal);
    }

    // The narrowed type walk (#962, the Opus final round): the $HOME path's own walk is the component link walk only, so a
    // socket in the real tree - outside the decision-named seed sources the seed may copy - is accepted. The seed never
    // reads it, so it never lands in the writable layer the restore sees.
    [Fact]
    public void AHomePathHoldingASocketOutsideTheSeedSources_IsAccepted()
    {
        RequireLinux();
        string candidate = Directory.CreateDirectory(Path.Combine(_home, ".dotnet")).FullName;
        Listen(Path.Combine(candidate, "peer.sock"));

        SandboxBindValidator.ValidateHomeThrowawayPath(candidate, _home);

        Assert.True(Directory.Exists(candidate), "the validator must not change the path.");
    }

    // A path that does not exist walks only its components: the caller seeds nothing and creates the empty mount point.
    [Fact]
    public void AHomePathThatDoesNotExist_IsAccepted()
    {
        RequireLinux();
        string candidate = Path.Combine(_home, ".dotnet");

        SandboxBindValidator.ValidateHomeThrowawayPath(candidate, _home);

        Assert.False(Directory.Exists(candidate), "the validator must not create the path.");
    }

    // M-2 (#962 review): a WARM $HOME path - one that gets no throwaway - is link-checked the same way: a ro-bind does
    // not follow symlinks, so a warm ~/.nuget that is a link would leave every restore write landing on the link's
    // target through the --dev-bind / /.
    [Fact]
    public void AWarmPathThatIsALink_IsRefused()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        string candidate = Path.Combine(_home, ".nuget");
        _ = Directory.CreateSymbolicLink(candidate, target);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(
            () => SandboxBindValidator.ValidateHomeWarmPath(candidate, _home));

        Assert.Contains(candidate, ex.Message, StringComparison.Ordinal);
        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
    }

    // A warm path that reaches its state through a link on a component below $HOME is refused the same way.
    [Fact]
    public void AWarmPathThatPassesThroughALink_IsRefused()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        _ = Directory.CreateSymbolicLink(Path.Combine(_home, ".local"), target);
        string candidate = Path.Combine(_home, ".local", "share", "NuGet");

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(
            () => SandboxBindValidator.ValidateHomeWarmPath(candidate, _home));

        Assert.Contains(candidate, ex.Message, StringComparison.Ordinal);
        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
    }

    // M-2: the same walk for a read-only destination of the restore plan that lies under $HOME - the packages root of
    // the default layout, an SDK installed under ~/.dotnet, a NuGet chain entry. The walk is the three-argument form
    // with "the restore sandbox" (#1070: the two-argument overload and its constant are gone); the first assertion pins
    // the composed subject, byte-identical to the wording the overload built.
    [Fact]
    public void AReadOnlyPathUnderTheHomeThatIsALink_IsRefused()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        string candidate = Path.Combine(_home, "sdk", "10.0.106");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
        _ = Directory.CreateSymbolicLink(candidate, target);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(
            () => SandboxBindValidator.ValidateHomeReadOnlyPath(candidate, _home, "the restore sandbox"));

        Assert.Contains("the restore sandbox's read-only path under $HOME", ex.Message, StringComparison.Ordinal);
        Assert.Contains(candidate, ex.Message, StringComparison.Ordinal);
        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
    }

    // A read-only destination under $HOME that is a real directory is accepted: the walk refuses links, not directories.
    [Fact]
    public void AReadOnlyPathUnderTheHomeThatIsReal_IsAccepted()
    {
        RequireLinux();
        string candidate = Directory.CreateDirectory(Path.Combine(_home, "sdk", "10.0.106")).FullName;

        SandboxBindValidator.ValidateHomeReadOnlyPath(candidate, _home, "the restore sandbox");

        Assert.True(Directory.Exists(candidate), "the validator must not change the path.");
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The type walk of the bind check is Linux only.");

    private void Listen(string path)
    {
        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _sockets.Add(socket);
        socket.Bind(new UnixDomainSocketEndPoint(path));
        socket.Listen(1);
    }

    private static void MakeFifo(string path)
    {
        ProcessStartInfo startInfo = new("mkfifo") { UseShellExecute = false };
        startInfo.ArgumentList.Add(path);
        using Process mkfifo = Process.Start(startInfo) ?? throw new InvalidOperationException("mkfifo did not start.");
        mkfifo.WaitForExit();
        Assert.Equal(0, mkfifo.ExitCode);
    }

    // A character device (major 1, minor 3); false when the host does not allow it.
    private static bool MakeDevice(string path)
    {
        ProcessStartInfo startInfo = new("mknod") { UseShellExecute = false };
        startInfo.ArgumentList.Add(path);
        startInfo.ArgumentList.Add("c");
        startInfo.ArgumentList.Add("1");
        startInfo.ArgumentList.Add("3");
        using Process mknod = Process.Start(startInfo) ?? throw new InvalidOperationException("mknod did not start.");
        mknod.WaitForExit();
        return mknod.ExitCode is 0;
    }
}
