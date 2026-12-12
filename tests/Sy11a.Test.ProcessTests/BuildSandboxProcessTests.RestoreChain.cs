using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Sy11a.Gate;

namespace Sy11a.Test.ProcessTests;

// The PR #1471 review's M1, m1 and m3 against the real restore chain (setpriv, the unshare anchor, pasta and bwrap): the
// chain dies with the process that started it, the restore holds no capability, and a host listener on IPv6 loopback is
// as unreachable from it as one on 127.0.0.1.
public sealed partial class BuildSandboxProcessTests
{
    private const string Sleep = "/usr/bin/sleep";

    private const string ZeroAddress = "00000000000000000000000000000000";

    // An IPv6 TCP connect to the given port on ::1 and on the namespace's IPv6 default gateway (read from
    // /proc/net/ipv6_route, which shows the child's own network namespace; a link-local gateway is scoped to its
    // interface), each bounded, one line per address: CONNECTED, or why not.
    private const string Ipv6ConnectProbe = """
        import socket, sys

        def gateway():
            try:
                with open("/proc/net/ipv6_route") as routes:
                    for line in routes:
                        fields = line.split()
                        if fields[0] == "0" * 32 and fields[1] == "00" and fields[4] != "0" * 32:
                            address = socket.inet_ntop(socket.AF_INET6, bytes.fromhex(fields[4]))
                            return address + "%" + fields[9] if address.startswith("fe80") else address
            except OSError:
                return None
            return None

        port = int(sys.argv[1])
        for name, address in (("loopback", "::1"), ("gateway", gateway())):
            if address is None:
                print("TCP6 " + name + " NOGATEWAY")
                continue
            try:
                socket.create_connection((address, port), timeout=3).close()
                print("TCP6 " + name + " CONNECTED")
            except OSError as error:
                print("TCP6 " + name + " FAILED " + str(error))
        """;

    // The starter of the death rows: runs the chain in the background, its output on /dev/null, and waits on its own stdin;
    // it exits when the test closes that stdin, or dies when the test kills it.
    private const string Starter = "\"$@\" </dev/null >/dev/null 2>&1 & read line";

    // The poll interval of the death rows.
    private static readonly TimeSpan _poll = TimeSpan.FromMilliseconds(100);

    // Starts the caller's listener, or skips the row on a host that cannot listen on its address (no IPv6 loopback).
    private static void StartOrSkip(TcpListener listener)
    {
        try
        {
            listener.Start();
        }
        catch (SocketException error)
        {
            Assert.Skip(string.Create(CultureInfo.InvariantCulture, $"this host cannot listen on {((IPEndPoint)listener.LocalEndpoint).Address}: {error.Message}"));
        }
    }

    // The control that the listener is reachable at all (from the test process, accepted, so a connection still pending
    // afterwards can only be the probe's), then the connect probe in `shape` against the listener's port.
    private static async Task<BuildProcessResult> ProbeTheListenerFromAsync(TcpListener listener, string shape, string probe, CancellationToken cancellationToken)
    {
        IPEndPoint endpoint = (IPEndPoint)listener.LocalEndpoint;
        using (TcpClient control = new(endpoint.AddressFamily))
        {
            await control.ConnectAsync(endpoint.Address, endpoint.Port, cancellationToken);
            using TcpClient accepted = await listener.AcceptTcpClientAsync(cancellationToken);
            Assert.True(accepted.Connected, "the premise: the host listener is reachable from the host");
        }

        return await RunInShapeAsync(shape, PythonProbe, probe, endpoint.Port.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    // The host's own IPv6 default route through a gateway (/proc/net/ipv6_route: destination ::/0 with a next hop).
    private static bool HostHasAnIpv6DefaultGateway()
    {
        const string routes = "/proc/net/ipv6_route";
        return File.Exists(routes)
            && File.ReadLines(routes)
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Any(fields => fields.Length > 4
                    && string.Equals(fields[0], ZeroAddress, StringComparison.Ordinal)
                    && string.Equals(fields[1], "00", StringComparison.Ordinal)
                    && !string.Equals(fields[4], ZeroAddress, StringComparison.Ordinal));
    }

    // Every process whose argument list holds `marker` as one argument, read from /proc/<pid>/cmdline (not pgrep -f, which
    // matches its own command line). A process gone between the listing and the read, or a zombie (an empty cmdline), is
    // not running and not listed.
    internal static List<(int Pid, string[] Arguments)> ProcessesWithArgument(string marker)
    {
        IEnumerable<(int Pid, string[] Arguments)> processes = Directory.EnumerateDirectories("/proc")
            .Select(directory => (Pid: ProcessId(directory), Arguments: CommandLine(directory)))
            .Where(process => process.Pid > 0 && process.Arguments.Contains(marker, StringComparer.Ordinal));
        return [.. processes];
    }

    private static int ProcessId(string directory)
        => int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) ? pid : 0;

    private static string[] CommandLine(string directory)
    {
        try
        {
            return File.ReadAllText(Path.Combine(directory, "cmdline")).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    // The chain is up (`up`: the sleep runs inside bwrap, and pasta in front of it) or gone (no process holds the marker).
    private static bool ChainIs(bool up, string marker, string pastaPath)
    {
        List<(int Pid, string[] Arguments)> chain = ProcessesWithArgument(marker);
        if (!up)
        {
            return chain.Count is 0;
        }

        return chain.Exists(process => process.Arguments is [Sleep, _])
            && chain.Exists(process => string.Equals(process.Arguments[0], pastaPath, StringComparison.Ordinal));
    }

    internal static string Describe(IEnumerable<(int Pid, string[] Arguments)> processes)
        => string.Join("; ", processes.Select(process => process.Pid.ToString(CultureInfo.InvariantCulture) + ": " + string.Join(' ', process.Arguments)));

    // Polls /proc (reads only) every 100 ms until the chain is up or gone (ChainIs) or `within` has passed; answers whether
    // it got there.
    private static async Task<bool> ChainBecomesAsync(bool up, string marker, string pastaPath, TimeSpan within, CancellationToken cancellationToken)
    {
        long start = TimeProvider.System.GetTimestamp();
        while (TimeProvider.System.GetElapsedTime(start) < within)
        {
            if (ChainIs(up, marker, pastaPath))
            {
                return true;
            }

            await Task.Delay(_poll, TimeProvider.System, cancellationToken);
        }

        return ChainIs(up, marker, pastaPath);
    }

    // The starter shell of the death rows over the restore chain that runs `/usr/bin/sleep <marker>` in `sandbox`.
    private static Process StartTheChainUnderAShell(BuildSandbox sandbox, string workingDirectory, string marker)
    {
        IReadOnlyList<string> bubblewrapArguments = BuildSandboxArguments.Build(sandbox, workingDirectory, Sleep, [marker]);
        (string program, IReadOnlyList<string> arguments) = BuildSandboxArguments.Command(sandbox, bubblewrapArguments);
        ProcessStartInfo startInfo = new("/bin/sh", ["-c", Starter, "sh", program, .. arguments])
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
        };
        return Process.Start(startInfo) ?? throw new InvalidOperationException("the starter shell did not start");
    }

    // Ends the starter shell: SIGKILL when `killed`, else a normal exit (its `read` sees the end of its stdin).
    private static void EndTheStarter(Process shell, bool killed)
    {
        if (killed)
        {
            shell.Kill();
            return;
        }

        shell.StandardInput.Close();
    }

    // Whatever the row's outcome: the shell and every process that still holds the marker are killed.
    private static void KillLeftovers(Process shell, string marker)
    {
        if (!shell.HasExited)
        {
            shell.Kill();
        }

        foreach ((int pid, _) in ProcessesWithArgument(marker))
        {
            KillQuietly(pid);
        }
    }

    internal static void KillQuietly(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            process.Kill();
        }
        catch (ArgumentException)
        {
            // already gone
        }
        catch (InvalidOperationException)
        {
            // already gone
        }
    }

    // The PR #1471 review's M1: the real restore chain, running a sleep with a unique argument, started by a shell that is
    // then killed (SIGKILL) or exits on its own. While the shell lives the chain is up (the sleep inside bwrap and pasta
    // are seen, so the row cannot pass on a chain that never started); within a few seconds of the shell's end no process
    // of the chain is left - setpriv's parent-death signal kills the anchor, and the anchor's PID namespace takes pasta,
    // bwrap and the sleep along. Leftovers are killed whatever the outcome.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheRestoreChain_WhoseStarterEnds_LeavesNoProcessBehindAsync(bool killed)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(File.Exists(Sleep), "the death rows need " + Sleep);
        using TempDirectory temp = new();
        BuildSandbox sandbox = Assert.IsType<BuildSandbox>(await SandboxOfAsync(TheRestoreShape, temp, ct));
        RestoreNetwork network = Assert.IsType<RestoreNetwork>(sandbox.OwnNetwork);
        string marker = "3000." + RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString(CultureInfo.InvariantCulture);
        using Process shell = StartTheChainUnderAShell(sandbox, temp.Path, marker);
        try
        {
            bool up = await ChainBecomesAsync(up: true, marker, network.PastaPath, TimeSpan.FromSeconds(30), ct);
            Assert.True(up, "the premise: the chain did not come up with pasta and the sleep; seen: " + Describe(ProcessesWithArgument(marker)));

            EndTheStarter(shell, killed);
            await shell.WaitForExitAsync(ct);
            bool gone = await ChainBecomesAsync(up: false, marker, network.PastaPath, TimeSpan.FromSeconds(5), ct);

            Assert.True(gone, "the restore chain outlived the process that started it: " + Describe(ProcessesWithArgument(marker)));
        }
        finally
        {
            KillLeftovers(shell, marker);
        }
    }

    // The PR #1471 review's m1: inside pasta's user namespace bwrap starts as root with a full bounding set, and drops every
    // capability (--cap-drop ALL): the restore's shell holds none - bounding, effective and permitted all empty - and runs
    // as the host user's real uid.
    [Fact]
    public async Task RunAsync_InTheRestoreShape_HoldsNoCapabilityAndTheRealUidAsync()
    {
        BuildProcessResult result = await RunInShapeAsync(
            TheRestoreShape, "grep -E '^(Uid|CapPrm|CapEff|CapBnd):' /proc/$$/status", probeSource: null, probeArgument: null, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Dictionary<string, string[]> status = result.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split([':', '\t', ' '], StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(fields => fields[0], fields => fields[1..], StringComparer.Ordinal);
        Assert.Equal(["0000000000000000"], status["CapBnd"]);
        Assert.Equal(["0000000000000000"], status["CapEff"]);
        Assert.Equal(["0000000000000000"], status["CapPrm"]);
        Assert.Equal(RealUserIdentity.UserId().ToString(CultureInfo.InvariantCulture), status["Uid"][0]);
    }

    // The PR #1471 review's m3, the gateway half: on a host with an IPv6 default route, the restore sandbox's own IPv6
    // gateway does not lead to a listener on the host's ::1 either (pasta runs with -T none and --no-map-gw). The sandbox
    // must have such a gateway for the row to say anything; where pasta gave it none the row skips.
    [Fact]
    public async Task RunAsync_InTheRestoreShape_AHostIpv6LoopbackListenerIsNotReachedThroughTheGatewayAsync()
    {
        Assert.SkipUnless(HostHasAnIpv6DefaultGateway(), "this host has no IPv6 default route through a gateway");
        using TcpListener listener = new(IPAddress.IPv6Loopback, 0);
        StartOrSkip(listener);

        BuildProcessResult result = await ProbeTheListenerFromAsync(listener, TheRestoreShape, Ipv6ConnectProbe, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.SkipWhen(result.Output.Contains("TCP6 gateway NOGATEWAY", StringComparison.Ordinal), "pasta gave the restore sandbox no IPv6 gateway on this host");
        Assert.Contains("TCP6 gateway FAILED", result.Output, StringComparison.Ordinal);
        Assert.False(listener.Pending(), "the host's ::1 listener has a connection from the restore sandbox");
    }
}
