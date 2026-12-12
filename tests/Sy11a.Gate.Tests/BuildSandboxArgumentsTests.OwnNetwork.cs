namespace Sy11a.Gate.Tests;

// #1438 part b: a restore runs in a network namespace of its own. Its sandbox value names that network
// (BuildSandbox.OwnNetwork), and the builder then starts `setpriv --pdeathsig KILL -- unshare <anchor options> -- unshare
// --kill-child -- pasta <options> -- bwrap ...` (the two unshares are the chain's lifetime anchor, the PR #1471 review's M1):
// bwrap carries no --unshare-net (pasta made the namespace), maps the host user's real ids back inside pasta's user
// namespace, drops every capability (--cap-drop ALL, the review's m1), and binds the gate-written resolv.conf over
// /etc/resolv.conf (or, since #1465, the first hop of its link chain under the closed /run) after every other bind. Every
// other shape (the build, the graph
// read, the load) keeps --unshare-net and starts bwrap alone.
public sealed partial class BuildSandboxArgumentsTests
{
    private static readonly RestoreNetworkPrograms _networkPrograms = new("/usr/bin/setpriv", "/usr/bin/unshare", "/usr/bin/pasta");

    // The ids the restore maps back, read the way the kernel reports them (the first field of /proc/self/status's Uid: and
    // Gid: lines is the real id), independent of the gate's own libc read.
    private static string RealId(string field)
    {
        string line = File.ReadLines("/proc/self/status").First(entry => entry.StartsWith(field + ":", StringComparison.Ordinal));
        return line.Split('\t', StringSplitOptions.RemoveEmptyEntries)[1];
    }

    // The prefix is fixed except for the three program paths, which come from the value - never a lookup by name. The
    // anchor: setpriv's parent-death signal on the outer unshare, which makes the user and PID namespace (with a fresh /proc)
    // and forks its init with --kill-child; the init, the inner unshare, forks pasta with --kill-child again.
    [Fact]
    public void RestoreNetworkPrefix_IsSetprivThenTheUnshareAnchorThenPastaWithItsFixedOptionsThenTheSeparator()
    {
        RestoreNetwork network = new("/opt/one/setpriv", "/opt/three/unshare", "/opt/two/pasta", "/opt/run/resolv.conf");

        IReadOnlyList<string> prefix = BuildSandboxArguments.RestoreNetworkPrefix(network);

        string[] expected =
        [
            "/opt/one/setpriv", "--pdeathsig", "KILL", "--",
            "/opt/three/unshare", "--user", "--map-current-user", "--pid", "--fork", "--kill-child", "--mount-proc", "--",
            "/opt/three/unshare", "--kill-child", "--",
            "/opt/two/pasta", "-f", "-q", "--config-net",
            "-t", "none", "-u", "none", "-T", "none", "-U", "none",
            "--no-map-gw", "--dns-forward", "169.254.1.1",
            "--",
        ];
        Assert.Equal(expected, prefix, StringComparer.Ordinal);
        Assert.Equal(RestoreNetwork.DnsForwardAddress, prefix[^2]);
    }

    // The command of a restore-shaped sandbox: setpriv by its path is the program, its arguments are the rest of the prefix,
    // then bwrap by its path, then bwrap's own list unchanged.
    [Fact]
    public void Command_ASandboxWithItsOwnNetwork_StartsSetprivWithThePrefixThenBwrapAndItsArguments()
    {
        using TempDirectory temp = new();
        BuildSandbox sandbox = new([], [], Bubblewrap, OwnNetwork: RestoreNetwork.Prepare(_networkPrograms, temp.Path));
        IReadOnlyList<string> bubblewrapArguments = BuildSandboxArguments.Build(sandbox, "/w", "/usr/bin/dotnet", ["restore"]);

        (string program, IReadOnlyList<string> arguments) = BuildSandboxArguments.Command(sandbox, bubblewrapArguments);

        IReadOnlyList<string> prefix = BuildSandboxArguments.RestoreNetworkPrefix(sandbox.OwnNetwork!);
        Assert.Equal(_networkPrograms.SetprivPath, program);
        Assert.Equal([.. prefix.Skip(1), Bubblewrap, .. bubblewrapArguments], arguments, StringComparer.Ordinal);
        Assert.Contains(_networkPrograms.UnsharePath, arguments, StringComparer.Ordinal);
        Assert.Contains(_networkPrograms.PastaPath, arguments, StringComparer.Ordinal);
    }

    // A sandbox with no network of its own (the build, the graph read, the load) starts bwrap alone, with its list unchanged.
    [Fact]
    public void Command_ASandboxWithoutItsOwnNetwork_StartsBwrapAloneWithItsArguments()
    {
        BuildSandbox sandbox = new([], [], Bubblewrap);
        IReadOnlyList<string> bubblewrapArguments = BuildSandboxArguments.Build(sandbox, "/w", "/usr/bin/dotnet", ["build"]);

        (string program, IReadOnlyList<string> arguments) = BuildSandboxArguments.Command(sandbox, bubblewrapArguments);

        Assert.Equal(Bubblewrap, program);
        Assert.Equal(bubblewrapArguments, arguments, StringComparer.Ordinal);
        Assert.Contains("--unshare-net", arguments, StringComparer.Ordinal);
        Assert.DoesNotContain(_networkPrograms.SetprivPath, arguments, StringComparer.Ordinal);
        Assert.DoesNotContain(_networkPrograms.UnsharePath, arguments, StringComparer.Ordinal);
        Assert.DoesNotContain(_networkPrograms.PastaPath, arguments, StringComparer.Ordinal);
    }

    // bwrap's own list for the restore shape: no --unshare-net; the user namespace with the real uid and gid and every
    // capability dropped in its place, among the closed side channels; the resolv.conf bound read-only over /etc/resolv.conf
    // (its first link hop under /run where the host links it there, #1465) after every other bind and right before the /run
    // remount and the environment flags. With those two changes taken out, the list is the default sandbox's element for element.
    [Fact]
    public void Build_ASandboxWithItsOwnNetwork_MapsTheRealIdsBackAndBindsItsResolvConfInsteadOfUnsharingTheNetwork()
    {
        using TempDirectory temp = new();
        string run = Directory.CreateDirectory(temp.Combine("run")).FullName;
        string trusted = Directory.CreateDirectory(temp.Combine("trusted")).FullName;
        BuildSandbox isolated = new([trusted], [run], Bubblewrap);
        RestoreNetwork network = RestoreNetwork.Prepare(_networkPrograms, run);

        List<string> own = [.. BuildSandboxArguments.Build(isolated with { OwnNetwork = network }, "/w", "dotnet", ["restore"])];
        List<string> isolatedList = [.. BuildSandboxArguments.Build(isolated, "/w", "dotnet", ["restore"])];

        Assert.DoesNotContain("--unshare-net", own, StringComparer.Ordinal);
        Assert.Equal(
            [
                "--unshare-pid", "--unshare-ipc", "--unshare-user", "--uid", RealId("Uid"), "--gid", RealId("Gid"), "--cap-drop", "ALL",
                "--new-session", "--die-with-parent",
            ],
            own.GetRange(0, 11));
        string destination = BuildSandboxArguments.ResolvConfDestination();
        int resolvConf = own.IndexOf(destination);
        Assert.Equal(["--ro-bind", Path.Combine(run, "resolv.conf"), destination], own.GetRange(resolvConf - 2, 3));
        Assert.Equal([.. RunRemount(), "--setenv"], own.GetRange(resolvConf + 1, RunRemount().Length + 1));
        Assert.True(own.LastIndexOf(trusted) < resolvConf, "the resolv.conf is bound before another bind.");
        own.RemoveRange(resolvConf - 2, 3);
        own.RemoveRange(2, 7);
        _ = isolatedList.Remove("--unshare-net");
        Assert.Equal(isolatedList, own, StringComparer.Ordinal);
    }

    // The resolv.conf is a read-only path like any other: one that does not exist fails closed (the restore never runs with
    // a resolver the gate did not write).
    [Fact]
    public void Build_ASandboxWhoseResolvConfIsMissing_IsRefused()
    {
        using TempDirectory temp = new();
        string missing = temp.Combine("absent", "resolv.conf");
        BuildSandbox sandbox = new([], [], Bubblewrap, OwnNetwork: new RestoreNetwork(_networkPrograms.SetprivPath, _networkPrograms.UnsharePath, _networkPrograms.PastaPath, missing));

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.Build(sandbox, "/w", "dotnet", []));

        Assert.Contains(missing, ex.Message, StringComparison.Ordinal);
    }
}
