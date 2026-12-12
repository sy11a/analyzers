using System.Diagnostics;
using System.Net.Sockets;
using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The host-socket rule of the sandbox bind check (decision 0009): a read-only bind of a directory that holds a listening Unix
/// socket would bring the host process behind it into the closed tmpfs. Binds real sockets under /tmp, so this is not a small
/// test; Linux only, because the mounts and /proc/net/unix are.
/// </summary>
public sealed class SandboxBindValidatorSocketTests : IDisposable
{
    private readonly string _root = Path.Combine("/tmp", "sy11a-bindsock-" + Guid.NewGuid().ToString("N"));
    private readonly List<Socket> _sockets = [];

    public SandboxBindValidatorSocketTests() => _ = Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (Socket socket in _sockets)
        {
            socket.Dispose();
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void DirectoryContainingAListeningUnixSocket_Throws()
    {
        RequireLinux();
        string directory = Directory.CreateDirectory(Path.Combine(_root, "tmux")).FullName;
        Listen(Path.Combine(directory, "default.sock"));

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([directory]));

        Assert.Contains("Unix socket", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DirectoryWithTheSocketInASubdirectory_Throws()
    {
        RequireLinux();
        string directory = Directory.CreateDirectory(Path.Combine(_root, "outer")).FullName;
        string inner = Directory.CreateDirectory(Path.Combine(directory, "inner")).FullName;
        Listen(Path.Combine(inner, "s.sock"));

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([directory]));

        Assert.Contains("Unix socket", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SocketFileItself_Throws()
    {
        RequireLinux();
        // Named like a known NuGet config file so it passes the plausibility rule and only the type walk can refuse it.
        string socket = Path.Combine(_root, "NuGet.config");
        Listen(socket);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([socket]));

        Assert.Contains("Unix socket", ex.Message, StringComparison.Ordinal);
    }

    // A socket in a sibling directory (or one whose name merely starts with the candidate's) is not under the candidate.
    [Fact]
    public void DirectoryNextToASocketDirectory_IsKept()
    {
        RequireLinux();
        string clean = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;
        string sockets = Directory.CreateDirectory(Path.Combine(_root, "feed-sockets")).FullName;
        Listen(Path.Combine(sockets, "s.sock"));

        IReadOnlyList<string> kept = SandboxBindValidator.Validate([clean]);

        Assert.Equal([clean], kept);
    }

    // .NET has no managed way to create a FIFO and the small-test tier bans processes, so this case lives here with mkfifo.
    [Fact]
    public async Task DirectoryContainingAFifo_ThrowsAsync()
    {
        RequireLinux();
        string directory = Directory.CreateDirectory(Path.Combine(_root, "pipes")).FullName;
        ProcessStartInfo startInfo = new("mkfifo") { UseShellExecute = false };
        startInfo.ArgumentList.Add(Path.Combine(directory, "p"));
        using Process mkfifo = Process.Start(startInfo) ?? throw new InvalidOperationException("mkfifo did not start.");
        await mkfifo.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, mkfifo.ExitCode);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([directory]));

        Assert.Contains("FIFO", ex.Message, StringComparison.Ordinal);
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The tmpfs mounts and /proc/net/unix are Linux only.");

    private void Listen(string path)
    {
        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _sockets.Add(socket);
        socket.Bind(new UnixDomainSocketEndPoint(path));
        socket.Listen(1);
    }
}
