using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Sy11a.Gate;

namespace Sy11a.Test.ProcessTests;

// The gate's build sandbox with a real bwrap (decision 0009, R-084). A shell script stands in for `dotnet`:
// BuildProcess runs it as the command after `--`, so what the script observes is what a build would see. Every
// sandbox binds the temp directory writable: it holds the script and is the build's working directory, which the
// closed tmpfs on /tmp would hide wherever TMPDIR points, bound or not.
[SupportedOSPlatform("linux")]
public sealed partial class BuildSandboxProcessTests
{
    // The bwrap full path every sandbox below carries (#951): resolved once with the trusted PATH — through #961's
    // ownership check, so a host whose PATH first offers a user-owned bwrap skips — never looked up again; the sandbox
    // value, not BuildProcess, decides which program runs.
    private static string? ResolveBubblewrap() => BuildSandboxProbe.ResolveBubblewrap(Path.GetTempPath()).Path;

    private static async Task<string> RequireSandboxAsync(CancellationToken cancellationToken)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        string? bubblewrap = ResolveBubblewrap();
        Assert.SkipUnless(bubblewrap is not null, "bwrap is not on a trusted PATH entry of this host");
        Assert.SkipUnless(await BuildSandboxProbe.IsAvailableAsync(bubblewrap, BuildSandboxProbe.ProbeTimeout, cancellationToken), "bwrap is not usable on this host");
        return bubblewrap;
    }

    private static string WriteScript(TempDirectory directory, string body)
    {
        string path = directory.Combine("fake-dotnet.sh");
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public async Task IsAvailableAsync_WhereBwrapWorks_ReturnsTrueAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        string? bubblewrap = ResolveBubblewrap();
        Assert.SkipUnless(bubblewrap is not null, "bwrap is not installed");
        bool available = await BuildSandboxProbe.IsAvailableAsync(bubblewrap, BuildSandboxProbe.ProbeTimeout, TestContext.Current.CancellationToken);
        Assert.SkipUnless(available, "bwrap is installed but blocked on this host (user namespaces)");

        Assert.True(available);
    }

    [Fact]
    public async Task RunAsync_AReadOnlyPathRejectsWrites_AWritablePathAcceptsThemAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string bubblewrap = await RequireSandboxAsync(ct);
        using TempDirectory temp = new();
        string readOnly = temp.Combine("ro");
        string writable = temp.Combine("rw");
        _ = Directory.CreateDirectory(readOnly);
        _ = Directory.CreateDirectory(writable);
        string script = WriteScript(temp, "if echo x > \"$1/f\" 2>/dev/null; then echo \"$1 WROTE\"; else echo \"$1 BLOCKED\"; fi\n"
            + "if echo x > \"$2/f\" 2>/dev/null; then echo \"$2 WROTE\"; else echo \"$2 BLOCKED\"; fi");

        BuildProcessResult result = await BuildProcess.RunAsync(script, [readOnly, writable], temp.Path, environment: null, new BuildSandbox([readOnly], [writable, temp.Path], bubblewrap), ct);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(readOnly + " BLOCKED", result.Output, StringComparison.Ordinal);
        Assert.Contains(writable + " WROTE", result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(readOnly, "f")));
        Assert.True(File.Exists(Path.Combine(writable, "f")));
    }

    [Fact]
    public async Task RunAsync_ANestedUserNamespaceCannotRemountOrUnmountTheReadOnlyPathWritableAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string bubblewrap = await RequireSandboxAsync(ct);
        using TempDirectory temp = new();
        string readOnly = temp.Combine("ro");
        _ = Directory.CreateDirectory(readOnly);
        string guarded = Path.Combine(readOnly, "guarded");
        await File.WriteAllTextAsync(guarded, "original", ct);
        string script = WriteScript(
            temp,
            "unshare -rm sh -c 'mount -o remount,rw \"$1\"; echo pwned > \"$1/guarded\"; umount \"$1\"; echo pwned > \"$1/guarded\"; echo pwned > \"$1/new\"' sh \"$1\" 2>&1\nexit 0");

        BuildProcessResult result = await BuildProcess.RunAsync(script, [readOnly], temp.Path, environment: null, new BuildSandbox([readOnly], [temp.Path], bubblewrap), ct);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("original", await File.ReadAllTextAsync(guarded, ct));
        Assert.False(File.Exists(Path.Combine(readOnly, "new")));
    }

    [Fact]
    public async Task RunAsync_StartedFromAThreadThatThenEnds_SurvivesAndExitsZeroNotSigkillAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string bubblewrap = await RequireSandboxAsync(ct);
        using TempDirectory temp = new();
        string script = WriteScript(temp, "sleep 4\necho done");
        Task<BuildProcessResult>? pending = null;
        Thread starter = new(() => pending = BuildProcess.RunAsync(script, [], temp.Path, environment: null, new BuildSandbox([], [temp.Path], bubblewrap), ct)) { IsBackground = true };
        starter.Start();
        starter.Join();

        Assert.NotNull(pending);
        BuildProcessResult result = await pending;

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("done", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_Sandboxed_AppendsNodeReuseOffAndSetsTheEnvironmentAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string bubblewrap = await RequireSandboxAsync(ct);
        using TempDirectory temp = new();
        string script = WriteScript(temp, "echo \"args:$*\"\necho \"reuse:$MSBUILDDISABLENODEREUSE\"\necho \"tmp:$TMPDIR\"\necho \"cwd:$(pwd)\"");

        BuildProcessResult result = await BuildProcess.RunAsync(script, ["build", "a.slnx"], temp.Path, environment: null, new BuildSandbox([], [temp.Path], bubblewrap), ct);

        Assert.Contains("args:build a.slnx -nodeReuse:false", result.Output, StringComparison.Ordinal);
        Assert.Contains("reuse:1", result.Output, StringComparison.Ordinal);
        Assert.Contains("tmp:/tmp", result.Output, StringComparison.Ordinal);
        Assert.Contains("cwd:" + temp.Path, result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_Sandboxed_ACallerNodeReuseSwitchIsNotDuplicatedAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string bubblewrap = await RequireSandboxAsync(ct);
        using TempDirectory temp = new();
        string script = WriteScript(temp, "echo \"args:$*\"");

        BuildProcessResult result = await BuildProcess.RunAsync(script, ["build", "-nr:true"], temp.Path, environment: null, new BuildSandbox([], [temp.Path], bubblewrap), ct);

        Assert.Contains("args:build -nr:true", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("-nodeReuse:false", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_Unsandboxed_AppendsNodeReuseOffAndDisablesReuseInTheEnvironmentAsync()
    {
        using TempDirectory temp = new();
        string script = WriteScript(temp, "echo \"args:$*\"\necho \"reuse:$MSBUILDDISABLENODEREUSE\"");

        BuildProcessResult result = await BuildProcess.RunAsync(script, ["build"], temp.Path, environment: null, sandbox: null, TestContext.Current.CancellationToken);

        Assert.Contains("args:build -nodeReuse:false", result.Output, StringComparison.Ordinal);
        Assert.Contains("reuse:1", result.Output, StringComparison.Ordinal);
    }

    // Condition (c): the compiler-server and MSBuild-node pipes live under /tmp; the sandbox replaces /tmp with an
    // empty tmpfs, so a host server listening there is unreachable and the build starts fresh nodes.
    [Fact]
    public async Task RunAsync_Sandboxed_DoesNotSeeTheHostTmpAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string bubblewrap = await RequireSandboxAsync(ct);
        string marker = "/tmp/sy11a-sandbox-marker-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(marker, "host", ct);
        try
        {
            using TempDirectory temp = new();
            string script = WriteScript(temp, "if [ -e \"$1\" ]; then echo VISIBLE; else echo HIDDEN; fi");

            BuildProcessResult result = await BuildProcess.RunAsync(script, [marker], temp.Path, environment: null, new BuildSandbox([], [temp.Path], bubblewrap), ct);

            Assert.Contains("HIDDEN", result.Output, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(marker);
        }
    }

    // The three shapes a child runs in (#1437, #1438): on the host (no sandbox - the control that proves a probe works),
    // in the build's sandbox (no network of its own: --unshare-net, as the build, the graph read and the load run) and in
    // the restore's (its own network: setpriv, the unshare anchor and pasta in front of bwrap, the restore plans' shape).
    private const string OnTheHost = "host";

    private const string TheBuildShape = "build";

    private const string TheRestoreShape = "restore";

    // The probes the sandboxed child runs: python3 by its fixed path, started by the shell body with the probe file as $1 and
    // the probe's one argument as $2.
    private const string Python = "/usr/bin/python3";

    private const string PythonProbe = "exec " + Python + " -I \"$1\" \"$2\"";

    // An AF_UNIX stream connect to the ABSTRACT name it is given (the leading NUL is the abstract namespace), and one line
    // that says what happened.
    private const string AbstractConnectProbe = """
        import socket, sys
        client = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        try:
            client.connect("\0" + sys.argv[1])
            print("CONNECTED")
        except OSError as error:
            print("REFUSED " + str(error.errno))
        """;

    // A TCP connect to the given port on 127.0.0.1 and on the namespace's default gateway (read from /proc/net/route, which
    // shows the child's own network namespace), each bounded, one line per address: CONNECTED, or why not.
    private const string LoopbackConnectProbe = """
        import socket, struct, sys

        def gateway():
            with open("/proc/net/route") as routes:
                for line in routes.readlines()[1:]:
                    fields = line.split()
                    if fields[1] == "00000000":
                        return socket.inet_ntoa(struct.pack("<L", int(fields[2], 16)))
            return None

        port = int(sys.argv[1])
        for name, address in (("loopback", "127.0.0.1"), ("gateway", gateway())):
            if address is None:
                print("TCP " + name + " NOGATEWAY")
                continue
            try:
                socket.create_connection((address, port), timeout=3).close()
                print("TCP " + name + " CONNECTED")
            except OSError as error:
                print("TCP " + name + " FAILED " + str(error))
        """;

    // The host's setpriv, unshare and pasta, resolved and probed as the sandbox decision does them; the row skips where they are
    // missing, untrusted or cannot give the sandbox a network namespace of its own (a skip is not a pass).
    private static async Task<RestoreNetworkPrograms> RequireRestoreNetworkAsync(string bubblewrap, CancellationToken cancellationToken)
    {
        Assert.SkipUnless(
            BuildSandboxProbe.TryResolveRestoreNetwork(Path.GetTempPath(), out RestoreNetworkPrograms? programs, out string? refusal),
            "setpriv, unshare or pasta is not on a trusted PATH entry of this host: " + refusal);
        Assert.SkipUnless(
            await BuildSandboxProbe.IsRestoreNetworkAvailableAsync(bubblewrap, programs, BuildSandboxProbe.ProbeTimeout, cancellationToken),
            "setpriv, unshare and pasta cannot give a sandbox a network namespace of its own on this host");
        return programs;
    }

    // The sandbox of a shape over `temp` (writable: it holds the script and is the working directory); null on the host. The
    // restore's resolv.conf is written into a run directory of its own under `temp`, as the restore plans write it.
    private static async Task<BuildSandbox?> SandboxOfAsync(string shape, TempDirectory temp, CancellationToken cancellationToken)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        if (shape is OnTheHost)
        {
            return null;
        }

        string bubblewrap = await RequireSandboxAsync(cancellationToken);
        BuildSandbox sandbox = new([], [temp.Path], bubblewrap);
        if (shape is TheBuildShape)
        {
            return sandbox;
        }

        RestoreNetworkPrograms programs = await RequireRestoreNetworkAsync(bubblewrap, cancellationToken);
        string run = Directory.CreateDirectory(temp.Combine("run")).FullName;
        return sandbox with { OwnNetwork = RestoreNetwork.Prepare(programs, run) };
    }

    // Runs the shell `body` (as the build's program, through BuildProcess) in the given shape. With a `probeSource` the
    // body gets the probe file (written into the writable temp directory) as $1 and `probeArgument` as $2; a python probe
    // (PythonProbe) skips the row on a host without python3.
    private static async Task<BuildProcessResult> RunInShapeAsync(string shape, string body, string? probeSource, string? probeArgument, CancellationToken cancellationToken)
    {
        Assert.SkipUnless(probeSource is null || File.Exists(Python), "the connect probes need " + Python);
        using TempDirectory temp = new();
        BuildSandbox? sandbox = await SandboxOfAsync(shape, temp, cancellationToken);
        string script = WriteScript(temp, body);
        IReadOnlyList<string> arguments = probeSource is null ? [] : [temp.WriteFile("probe.py", probeSource), probeArgument ?? string.Empty];
        return await BuildProcess.RunAsync(script, arguments, temp.Path, environment: null, sandbox, cancellationToken);
    }

    // #1437, #1438: a listening abstract unix socket in the test process - the host's network namespace, where the X server
    // and the session manager listen - and a child that connects to it. On the host the connect succeeds (the control: the
    // probe works); neither sandbox reaches it - the build's has no network, the restore's is pasta's own namespace. The
    // probe prints exactly one of the two words.
    [Theory]
    [InlineData(OnTheHost, "CONNECTED", "REFUSED")]
    [InlineData(TheBuildShape, "REFUSED", "CONNECTED")]
    [InlineData(TheRestoreShape, "REFUSED", "CONNECTED")]
    public async Task RunAsync_AHostAbstractUnixSocket_IsReachedOnlyFromTheHostAsync(string shape, string expected, string other)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string name = "sy11a-1438-" + Guid.NewGuid().ToString("N");
        using Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint("\0" + name));
        listener.Listen(4);

        BuildProcessResult result = await RunInShapeAsync(shape, PythonProbe, AbstractConnectProbe, name, ct);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(expected, result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(other, result.Output, StringComparison.Ordinal);
    }

    // #1438 part b: a TCP listener on the host's 127.0.0.1 - or, the PR #1471 review's m3, on its ::1 (skipped on a host
    // without IPv6 loopback) - is reached from the test process and from the host child (the controls) and from neither
    // sandbox, neither through the sandbox's loopback nor through its default gateway (pasta runs with -T none and
    // --no-map-gw); the listener never sees a connection from a sandbox.
    [Theory]
    [InlineData(OnTheHost, false)]
    [InlineData(TheBuildShape, false)]
    [InlineData(TheRestoreShape, false)]
    [InlineData(OnTheHost, true)]
    [InlineData(TheBuildShape, true)]
    [InlineData(TheRestoreShape, true)]
    public async Task RunAsync_AHostLoopbackTcpListener_IsReachedOnlyFromTheHostAsync(string shape, bool ipv6)
    {
        (IPAddress loopback, string probe, string family) = ipv6
            ? (IPAddress.IPv6Loopback, Ipv6ConnectProbe, "TCP6")
            : (IPAddress.Loopback, LoopbackConnectProbe, "TCP");
        using TcpListener listener = new(loopback, 0);
        StartOrSkip(listener);

        BuildProcessResult result = await ProbeTheListenerFromAsync(listener, shape, probe, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(family + " loopback ", result.Output, StringComparison.Ordinal);
        Assert.Contains(family + " gateway ", result.Output, StringComparison.Ordinal);
        if (shape is OnTheHost)
        {
            Assert.Contains(family + " loopback CONNECTED", result.Output, StringComparison.Ordinal);
            return;
        }

        Assert.DoesNotContain("CONNECTED", result.Output, StringComparison.Ordinal);
        Assert.False(listener.Pending(), "the host's loopback listener has a connection from the sandbox");
    }

    // #1438 part b: the restore sandbox's own exit code comes back through setpriv, the unshare anchor and pasta unchanged.
    [Fact]
    public async Task RunAsync_InTheRestoreShape_PassesTheChildsExitCodeThroughAsync()
    {
        BuildProcessResult result = await RunInShapeAsync(TheRestoreShape, "exit 7", probeSource: null, probeArgument: null, TestContext.Current.CancellationToken);

        Assert.Equal(7, result.ExitCode);
    }

    // #1438 part b: pasta's user namespace maps the user to root; bwrap maps the host user's real ids back, so the restore
    // runs as the owner of $HOME and of the repository, as under the plain sandbox.
    [Fact]
    public async Task RunAsync_InTheRestoreShape_RunsAsTheHostUserAsync()
    {
        BuildProcessResult result = await RunInShapeAsync(TheRestoreShape, "echo \"uid:$(id -u) gid:$(id -g)\"", probeSource: null, probeArgument: null, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        // The test process's own ids, read through libc on the host (outside any namespace).
        string uid = RealUserIdentity.UserId().ToString(CultureInfo.InvariantCulture);
        string gid = RealUserIdentity.GroupId().ToString(CultureInfo.InvariantCulture);
        Assert.Contains($"uid:{uid} gid:{gid}", result.Output, StringComparison.Ordinal);
    }

    // #1438 part b: the restore resolves names through pasta's forwarder and nothing else - /etc/resolv.conf inside is the
    // gate-written file. (DNS itself is not exercised: no unit row depends on the network outside.)
    [Fact]
    public async Task RunAsync_InTheRestoreShape_SeesTheGateWrittenResolvConfAsync()
    {
        BuildProcessResult result = await RunInShapeAsync(TheRestoreShape, "cat /etc/resolv.conf", probeSource: null, probeArgument: null, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(RestoreNetwork.ResolvConfContent.Trim(), result.Output.Trim());
    }

    // #1438 (a)'s review: the build's shape - the graph read's since part a - and the restore's both run in a network
    // namespace that is not the host's (the namespace link inside differs from the test process's).
    [Theory]
    [InlineData(TheBuildShape)]
    [InlineData(TheRestoreShape)]
    public async Task RunAsync_ASandbox_RunsInANetworkNamespaceOtherThanTheHostsAsync(string shape)
    {
        string host = Assert.IsType<string>(new FileInfo("/proc/self/ns/net").LinkTarget);

        BuildProcessResult result = await RunInShapeAsync(shape, "echo \"ns:$(readlink /proc/self/ns/net)\"", probeSource: null, probeArgument: null, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("ns:net:[", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("ns:" + host, result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_AMissingReadOnlyPath_ThrowsBuildSandboxExceptionInsteadOfReturningAResultAsync()
    {
        using TempDirectory temp = new();
        string script = WriteScript(temp, "exit 0");
        string missing = temp.Combine("no-such-root");

        BuildSandboxException exception = await Assert.ThrowsAsync<BuildSandboxException>(
            async () => await BuildProcess.RunAsync(script, [], temp.Path, environment: null, new BuildSandbox([missing], [temp.Path], "/usr/bin/bwrap"), TestContext.Current.CancellationToken));

        Assert.Contains(missing, exception.Message, StringComparison.Ordinal);
    }
}
