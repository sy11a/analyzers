using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The network namespace of the bubblewrap probes (#1437, #1438 part b): the availability probe runs the build's shape, so its
/// argument list carries <c>--unshare-net</c> (a host where bwrap cannot give the build a network namespace of its own answers
/// "no sandbox"); the restore-network probe and the http-cache overlay probe with the decision's network programs mirror the
/// restore, so they start setpriv, which runs the unshare anchor and pasta in front of bwrap, and bwrap carries no
/// <c>--unshare-net</c> but drops every capability and binds the probe's own resolv.conf over /etc/resolv.conf; the overlay probe without network programs runs the plain sandbox. A fake
/// bwrap or setpriv records the argument list the probe starts it with, one argument per line, and exits with a fixed code.
/// The fakes are shell scripts, so the class is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxProbeNetworkTests : IDisposable
{
    private readonly string _directory = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-probe-net-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string ArgumentsFile => Path.Combine(_directory, "arguments.txt");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // A program that writes every argument it gets on a line of its own and exits with `exitCode`.
    private string PlantRecordingProgram(string name, int exitCode = 0)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllText(path, "#!/bin/sh\nprintf '%s\\n' \"$@\" > '" + ArgumentsFile + "'\nexit " + exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private string PlantRecordingBwrap() => PlantRecordingProgram("bwrap");

    // The decision's network programs with a recording setpriv: the probe starts setpriv, so the fake sees the whole chain.
    private RestoreNetworkPrograms RecordingNetwork(int exitCode = 0) => new(PlantRecordingProgram("setpriv", exitCode), "/usr/bin/unshare", "/usr/bin/pasta");

    private string OverlayUnderHome(out string home)
    {
        home = Directory.CreateDirectory(Path.Combine(_directory, "home")).FullName;
        return Directory.CreateDirectory(Path.Combine(home, ".local", "share", "NuGet", "http-cache")).FullName;
    }

    // The chain a restore-shaped probe starts (setpriv's arguments, the prefix without setpriv's path), then bwrap by its path,
    // then bwrap's list without --unshare-net and with the probe's own resolv.conf bound over /etc/resolv.conf - a file in a
    // directory of the probe's own, gone when the probe ends.
    private static void AssertRestoreChain(List<string> arguments, string bubblewrap)
    {
        Assert.Equal(
            [
                "--pdeathsig", "KILL", "--",
                "/usr/bin/unshare", "--user", "--map-current-user", "--pid", "--fork", "--kill-child", "--mount-proc", "--",
                "/usr/bin/unshare", "--kill-child", "--",
                "/usr/bin/pasta", "-f", "-q", "--config-net",
            ],
            arguments.GetRange(0, 18));
        int bwrap = arguments.IndexOf(bubblewrap);
        Assert.Equal("--", arguments[bwrap - 1]);
        Assert.Equal(RestoreNetwork.DnsForwardAddress, arguments[bwrap - 2]);
        Assert.Equal(["--unshare-pid", "--unshare-ipc", "--unshare-user", "--uid"], arguments.GetRange(bwrap + 1, 4));
        Assert.Equal(["--cap-drop", "ALL", "--new-session"], arguments.GetRange(bwrap + 8, 3));
        Assert.DoesNotContain("--unshare-net", arguments, StringComparer.Ordinal);
        // #1465: over /etc/resolv.conf, or the first hop of its link chain under the closed /run where the host links it there.
        int mount = arguments.IndexOf(BuildSandboxArguments.ResolvConfDestination());
        Assert.True(mount >= 2, "the probe's resolv.conf is not bound at " + BuildSandboxArguments.ResolvConfDestination());
        Assert.Equal("--ro-bind", arguments[mount - 2]);
        string resolvConf = arguments[mount - 1];
        Assert.Equal("resolv.conf", Path.GetFileName(resolvConf));
        Assert.StartsWith("sy11a-restore-network-probe-", Path.GetFileName(Path.GetDirectoryName(resolvConf)), StringComparison.Ordinal);
        Assert.False(File.Exists(resolvConf), "the probe left its resolv.conf behind");
    }

    private List<string> RecordedArguments()
    {
        Assert.True(File.Exists(ArgumentsFile), "the probe did not start the fake bwrap");
        return [.. File.ReadAllLines(ArgumentsFile)];
    }

    private static void RequireProbePlatform()
        => Assert.SkipUnless(BuildSandboxProbe.IsSupportedPlatform && BuildSandboxProbe.ResolveTrueExecutable() is not null, "the probes need Linux and a fixed true");

    [Fact]
    public async Task TheAvailabilityProbe_UnsharesTheNetworkRightAfterTheIpcNamespaceAsync()
    {
        RequireProbePlatform();
        string bwrap = PlantRecordingBwrap();

        bool available = await BuildSandboxProbe.IsAvailableAsync(bwrap, BuildSandboxProbe.ProbeTimeout, Token);

        Assert.True(available, "the recording bwrap exits 0, so the probe answers yes");
        List<string> arguments = RecordedArguments();
        Assert.Equal(["--unshare-pid", "--unshare-ipc", "--unshare-net", "--new-session", "--die-with-parent"], arguments.GetRange(0, 5));
    }

    // Without network programs the overlay probe runs the plain sandbox: --unshare-net, bwrap started alone.
    [Fact]
    public void TheOverlayProbeWithoutNetworkPrograms_UnsharesTheNetwork()
    {
        RequireProbePlatform();
        string bwrap = PlantRecordingBwrap();
        string overlay = OverlayUnderHome(out string home);

        bool succeeded = BuildSandboxProbe.TmpOverlayProbeSucceeds(bwrap, overlay, home);

        Assert.True(succeeded, "the recording bwrap exits 0, so the probe answers yes");
        List<string> arguments = RecordedArguments();
        Assert.Equal(["--unshare-pid", "--unshare-ipc", "--unshare-net", "--new-session", "--die-with-parent"], arguments.GetRange(0, 5));
        Assert.Contains("--overlay-src", arguments, StringComparer.Ordinal);
    }

    // #1438 part b: with the decision's network programs the overlay probe runs the restore's shape that mounts the overlay.
    [Fact]
    public void TheOverlayProbeWithNetworkPrograms_RunsTheRestoresChain()
    {
        RequireProbePlatform();
        string bwrap = PlantRecordingBwrap();
        RestoreNetworkPrograms network = RecordingNetwork();
        string overlay = OverlayUnderHome(out string home);

        bool succeeded = BuildSandboxProbe.TmpOverlayProbeSucceeds(bwrap, overlay, home, network);

        Assert.True(succeeded, "the recording setpriv exits 0, so the probe answers yes");
        List<string> arguments = RecordedArguments();
        AssertRestoreChain(arguments, bwrap);
        Assert.Contains("--overlay-src", arguments, StringComparer.Ordinal);
    }

    // #1438 part b: the restore-network probe starts the restore's chain running the fixed `true`; exit 0 is its only yes.
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task TheRestoreNetworkProbe_RunsTheRestoresChain_AndAnswersByItsExitCodeAsync(int exitCode, bool expected)
    {
        RequireProbePlatform();
        string bwrap = PlantRecordingBwrap();

        bool available = await BuildSandboxProbe.IsRestoreNetworkAvailableAsync(bwrap, RecordingNetwork(exitCode), BuildSandboxProbe.ProbeTimeout, Token);

        Assert.Equal(expected, available);
        List<string> arguments = RecordedArguments();
        AssertRestoreChain(arguments, bwrap);
        Assert.Equal(BuildSandboxProbe.ResolveTrueExecutable(), arguments[^1]);
    }

    // #972's full-path rule holds for the chain: a setpriv, unshare or pasta that is not fully qualified is "no", nothing
    // starts.
    [Theory]
    [InlineData("setpriv", "/usr/bin/unshare", "/usr/bin/pasta")]
    [InlineData("/usr/bin/setpriv", "unshare", "/usr/bin/pasta")]
    [InlineData("/usr/bin/setpriv", "/usr/bin/unshare", "pasta")]
    public async Task TheRestoreNetworkProbe_AProgramNotFullyQualified_AnswersNoAsync(string setpriv, string unshare, string pasta)
    {
        RequireProbePlatform();
        string bwrap = PlantRecordingBwrap();

        bool available = await BuildSandboxProbe.IsRestoreNetworkAvailableAsync(bwrap, new RestoreNetworkPrograms(setpriv, unshare, pasta), BuildSandboxProbe.ProbeTimeout, Token);

        Assert.False(available, "a relative network program passed the probe");
        Assert.False(File.Exists(ArgumentsFile), "the probe started a program");
    }
}
