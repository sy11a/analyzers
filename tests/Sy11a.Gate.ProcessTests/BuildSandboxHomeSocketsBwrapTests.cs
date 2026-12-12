using System.Net.Sockets;
using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1473 and #1474 in a real bwrap, under sy11a-arch's load plan (<see cref="ToolLoadSandbox"/>, the plan with no network of
/// its own) over the fixture home: the read-only <c>$HOME</c> bind stops writes, not <c>connect()</c> to a Unix socket or
/// <c>open()</c> of a FIFO, so a listening socket under <c>~/.cache</c>, <c>~/.ssh</c> or <c>~/.gnupg</c>, and the .NET
/// diagnostics socket, a debugger FIFO and a sibling run tree in a TMPDIR under <c>$HOME</c> are absent inside; the run
/// directory there is bound back and stays writable (a guard row: it passes on the base by design). The host's
/// <c>/dev/shm</c> entries are invisible inside, and a file written to <c>/dev/shm</c> inside never reaches the host. No .NET
/// process inside opens its diagnostics IPC: <c>DOTNET_EnableDiagnostics</c> is <c>0</c> even when the host sets it to
/// <c>1</c>. The fixture home lies directly under a short temp root and every socket path is asserted under the 108-byte
/// <c>sun_path</c> limit and listening on the host before the row asserts it absent inside, so no row passes on a socket that
/// was never made. Skips on a host without a trusted, working bwrap, as the neighbouring real-bwrap rows do. On the base
/// commit (8147d6a44) every row but the guard fails.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxHomeSocketsBwrapTests : IDisposable
{
    private const string ProbeScript = "for p; do if [ -e \"$p\" ] || [ -L \"$p\" ]; then echo \"present $p\"; else echo \"absent $p\"; fi; done";

    private readonly ProcessStateScope _state = new("TMPDIR", "DOTNET_EnableDiagnostics");

    private readonly ToolPlanFixture _fixture = new("sy11a-hs-");

    private readonly List<Socket> _sockets = [];

    private readonly List<string> _shmFiles = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (Socket socket in _sockets)
        {
            socket.Dispose();
        }

        foreach (string file in _shmFiles)
        {
            File.Delete(file);
        }

        _state.Dispose();
        _fixture.Dispose();
    }

    // A Unix socket listening at `path`, checked on the host (ListeningUnixSocket), disposed with the class.
    private void ListenAt(string path) => _sockets.Add(ListeningUnixSocket.ListenAt(path));

    // The load plan over the fixture, its run directory `run` (the fixture's by default), started in a real bwrap with
    // `script`; answers the stdout lines.
    private async Task<string[]> RunInLoadSandboxAsync(string script, IReadOnlyList<string> args, string? run = null)
    {
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_fixture.Repository, Token);
        BuildSandbox sandbox = _fixture.Plan(ToolPlanFixture.Load, bubblewrap: bubblewrap, run: run);
        return await SandboxAttacks.RunInBwrapAsync(sandbox, _fixture.Repository, script, args, Token);
    }

    private static void AssertAbsent(string[] lines, IEnumerable<string> paths)
    {
        Assert.All(paths, path => Assert.Contains("absent " + path, lines, StringComparer.Ordinal));
        Assert.DoesNotContain(lines, line => line.StartsWith("present ", StringComparison.Ordinal));
    }

    // A socket some host process listens on under ~/.cache (the host builds' TMPDIR), ~/.ssh (the ssh agent) or ~/.gnupg
    // (gpg-agent): neither the socket nor its folder is there inside.
    [Theory]
    [InlineData(".cache")]
    [InlineData(".ssh")]
    [InlineData(".gnupg")]
    public async Task InTheLoadSandbox_AListeningSocketUnderAHomeFolder_IsAbsentAsync(string folder)
    {
        string directory = _fixture.Folder(Path.Combine("home", folder, "x"));
        string socket = Path.Combine(directory, "s");
        ListenAt(socket);

        string[] lines = await RunInLoadSandboxAsync(ProbeScript, [socket, directory]);

        AssertAbsent(lines, [socket, directory]);
    }

    // The run's TMPDIR under $HOME, outside the home folders (closed as the run's temp root) or under ~/.cache (closed by that
    // folder's tmpfs): the host's .NET diagnostics socket, a debugger FIFO and a sibling run's tree there are absent inside.
    [Theory]
    [InlineData("t")]
    [InlineData(".cache/t")]
    public async Task InTheLoadSandbox_TheSocketsFifosAndSiblingRunsOfATempDirectoryUnderTheHome_AreAbsentAsync(string placement)
    {
        TempDirectoryRun run = await TempDirectoryUnderTheHomeAsync(placement);

        string[] lines = await RunInLoadSandboxAsync(ProbeScript, run.Hidden, run.Run);

        AssertAbsent(lines, run.Hidden);
    }

    // The guard of the row above: the run directory under that TMPDIR is bound back, present and writable inside, and the
    // write reaches the host.
    [Theory]
    [InlineData("t")]
    [InlineData(".cache/t")]
    public async Task InTheLoadSandbox_TheRunDirectoryUnderATempDirectoryUnderTheHome_IsWritableAsync(string placement)
    {
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_fixture.Repository, Token);
        TempDirectoryRun run = await TempDirectoryUnderTheHomeAsync(placement);
        string probe = Path.Combine(run.Run, "probe");
        BuildSandbox sandbox = _fixture.Plan(ToolPlanFixture.Load, bubblewrap: bubblewrap, run: run.Run);

        string[] lines = await ToolPlanFixture.WriteInBwrapAsync(sandbox, _fixture.Repository, [probe], Token);

        Assert.Contains("wrote " + probe, lines, StringComparer.Ordinal);
        Assert.Equal("x", await File.ReadAllTextAsync(probe, Token));
    }

    // #1474: an entry the host has in /dev/shm is not there inside (nothing is: the sandbox's /dev/shm is a fresh tmpfs), and
    // the file the sandbox writes to its /dev/shm never appears on the host.
    [Fact]
    public async Task InTheLoadSandbox_TheHostsDevShm_IsInvisibleAndUntouchedAsync()
    {
        Assert.SkipUnless(Directory.Exists("/dev/shm"), "this host has no /dev/shm");
        string name = "sy11a-1474-" + Guid.NewGuid().ToString("N");
        string host = Path.Combine("/dev/shm", name + "-host");
        string inside = Path.Combine("/dev/shm", name + "-inside");
        _shmFiles.AddRange([host, inside]);
        await File.WriteAllTextAsync(host, "host", Token);
        Assert.True(File.Exists(host), "the host's /dev/shm took no file");
        const string Script = "[ -e \"$1\" ] && echo \"present $1\" || echo \"absent $1\"; echo \"listed:$(ls -A /dev/shm | tr '\\n' ' ')\"; "
            + "if printf x > \"$2\"; then echo wrote; else echo refused; fi";

        string[] lines = await RunInLoadSandboxAsync(Script, [host, inside]);

        Assert.Contains("absent " + host, lines, StringComparer.Ordinal);
        Assert.Contains("listed:", lines, StringComparer.Ordinal);
        Assert.Contains("wrote", lines, StringComparer.Ordinal);
        Assert.False(File.Exists(inside), "the file the sandbox wrote to /dev/shm reached the host");
        Assert.Equal("host", await File.ReadAllTextAsync(host, Token));
    }

    // #1473: DOTNET_EnableDiagnostics is 0 inside, though the host sets it to 1.
    [Fact]
    public async Task InTheLoadSandbox_DotnetEnableDiagnosticsIsZeroAsync()
    {
        Environment.SetEnvironmentVariable("DOTNET_EnableDiagnostics", "1");

        string[] lines = await RunInLoadSandboxAsync("echo \"diagnostics:${DOTNET_EnableDiagnostics-unset}\"", []);

        Assert.Equal("diagnostics:0", Assert.Single(lines, line => line.StartsWith("diagnostics:", StringComparison.Ordinal)));
    }

    // TMPDIR set to <home>/<placement>, the run directory made there the way sy11a-arch makes it, and beside it a listening
    // diagnostics socket named the way the runtime names its own, a debugger FIFO and a sibling run's tree, all checked on
    // the host.
    private async Task<TempDirectoryRun> TempDirectoryUnderTheHomeAsync(string placement)
    {
        string temp = _fixture.Folder(Path.Combine("home", placement));
        Environment.SetEnvironmentVariable("TMPDIR", temp);
        string run = ToolSandboxPlan.CreateRunDirectory("sy11a-hs-").FullName;
        Assert.Equal(temp, Path.GetDirectoryName(run));
        string socket = Path.Combine(temp, "dotnet-diagnostic-1-1-socket");
        ListenAt(socket);
        string fifo = Path.Combine(temp, "clr-debug-pipe-1-1-in");
        await ToolPlanFixture.MakeFifoAsync(fifo, Token);
        string sibling = Directory.CreateDirectory(Path.Combine(temp, "sy11a-hs-other")).FullName;
        string secret = Path.Combine(sibling, "secret");
        await File.WriteAllTextAsync(secret, "other run", Token);
        Assert.True(Path.Exists(fifo) && File.Exists(secret), "the host side of the TMPDIR is incomplete");
        return new TempDirectoryRun(run, [socket, fifo, sibling, secret]);
    }

    private sealed record TempDirectoryRun(string Run, IReadOnlyList<string> Hidden);
}
