using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The sandbox decision shared by the lint and sy11a-arch (#1369, <see cref="BuildSandboxProbe.ResolveAvailableAsync"/> and
/// <see cref="BubblewrapDecision"/>): a bwrap the ownership check refuses, no bwrap on any trusted PATH entry, and a bwrap whose
/// probe fails are each a refusal with its own words; a trusted bwrap that runs the probe answers its full path. Since #1438
/// part b the decision resolves setpriv, unshare and pasta the same way, in that order, and probes the restore's chain: a
/// missing or refused setpriv, unshare or pasta (the first in the chain's order named), and a chain whose probe fails, are
/// refusals too (fail closed, naming passt and util-linux), and an available decision carries the three resolved paths. The PATH is process wide and is put back, and so is the ownership seam the stand-in rows trust their
/// programs through. Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class BubblewrapDecisionTests : IDisposable
{
    private const string Missing = "bubblewrap is missing; on Linux the gate does not build without its sandbox (decision 0009)";

    private const string ProbeFailed = "bubblewrap is missing or cannot create the sandbox's namespaces (user, PID, IPC, network); on Linux the gate does not build without its sandbox (decision 0009)";

    private const string Passt = "install passt for pasta (`dnf install passt` / `apt install passt`) and util-linux for setpriv and unshare";

    private readonly ProcessStateScope _state = new();

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-bwrap-decision-").FullName);

    private readonly string _hostPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _state.Dispose();
        PlantedGit.RemoveQuietly(_root);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Repository => Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;

    private string Marker => Path.Combine(_root, "bwrap-ran");

    private string Bin => Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;

    // A stand-in program in the fixture's bin that leaves `<name>-ran` in the fixture root and exits with the given code.
    private string PlantProgram(string name, int exitCode)
    {
        string path = Path.Combine(Bin, name);
        File.WriteAllText(path, "#!/bin/sh\n: > '" + Path.Combine(_root, name + "-ran") + "'\nexit " + exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private string PlantBwrap(int exitCode) => PlantProgram("bwrap", exitCode);

    // The decision over the fixture's bin alone on the PATH: a stand-in bwrap exiting with `exitCode`, and the stand-ins of
    // `networkPrograms` (setpriv exiting with `chainExitCode` - the restore-network probe starts it - and unshare and pasta,
    // never started by a stand-in setpriv), every program trusted through the ownership seam.
    private async Task<(BubblewrapDecision Decision, string Planted)> DecideWithTrustedStandInAsync(int exitCode, int chainExitCode = 0, params string[] networkPrograms)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the probe runs on Linux only");
        string planted = PlantBwrap(exitCode);
        foreach (string program in networkPrograms.Length is 0 ? ["setpriv", "unshare", "pasta"] : networkPrograms)
        {
            _ = PlantProgram(program, program is "setpriv" ? chainExitCode : 0);
        }

        ProcessStateScope.SetPath(Path.GetDirectoryName(planted)!);
        RootOwnedSeam.Set();
        return (await BuildSandboxProbe.ResolveAvailableAsync(Repository, Token), planted);
    }

    [Fact]
    public void Available_GivesItsPath()
    {
        BubblewrapDecision decision = BubblewrapDecision.Available("/usr/bin/bwrap");

        Assert.True(decision.TryGetPath(out string? path, out string? refusal));
        Assert.Equal("/usr/bin/bwrap", path);
        Assert.Null(refusal);
    }

    // #1438 part b: the one-argument factory carries no network programs (a restore plan refuses such a decision); the
    // two-argument factory carries them and refuses a null.
    [Fact]
    public void Available_CarriesTheNetworkProgramsOnlyWhenGiven()
    {
        RestoreNetworkPrograms network = new("/usr/bin/setpriv", "/usr/bin/unshare", "/usr/bin/pasta");

        Assert.Null(BubblewrapDecision.Available("/usr/bin/bwrap").Network);
        Assert.Same(network, BubblewrapDecision.Available("/usr/bin/bwrap", network).Network);
        Assert.Null(BubblewrapDecision.Refused("no sandbox here").Network);
        _ = Assert.Throws<ArgumentNullException>(() => BubblewrapDecision.Available("/usr/bin/bwrap", network: null!));
    }

    [Fact]
    public void Refused_GivesItsRefusal()
    {
        BubblewrapDecision decision = BubblewrapDecision.Refused("no sandbox here");

        Assert.False(decision.TryGetPath(out string? path, out string? refusal));
        Assert.Null(path);
        Assert.Equal("no sandbox here", refusal);
    }

    [Fact]
    public async Task NoBwrapOnAnyPathEntry_IsTheMissingRefusalAsync()
    {
        ProcessStateScope.SetPath(Directory.CreateDirectory(Path.Combine(_root, "empty-bin")).FullName);

        BubblewrapDecision decision = await BuildSandboxProbe.ResolveAvailableAsync(Repository, Token);

        Assert.False(decision.TryGetPath(out _, out string? refusal));
        Assert.Equal(Missing, refusal);
    }

    // A bwrap the ownership check refuses (the test's own, user-owned file): the check's words, and the program never runs.
    [Fact]
    public async Task ARefusedProgram_IsTheOwnershipRefusalAndNeverRunsAsync()
    {
        string planted = PlantBwrap(exitCode: 0);
        ProcessStateScope.SetPath(Path.GetDirectoryName(planted)!);

        BubblewrapDecision decision = await BuildSandboxProbe.ResolveAvailableAsync(Repository, Token);

        Assert.False(decision.TryGetPath(out string? path, out string? refusal));
        Assert.Null(path);
        Assert.NotNull(refusal);
        Assert.NotEqual(Missing, refusal, StringComparer.Ordinal);
        Assert.NotEqual(ProbeFailed, refusal, StringComparer.Ordinal);
        Assert.Contains(Path.GetDirectoryName(planted)!, refusal, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker), "the refused bwrap was started");
    }

    // A trusted bwrap (the seam answers root-owned) whose probe exits nonzero: the probe's refusal, after one start.
    [Fact]
    public async Task AFailedProbe_IsTheProbeRefusalAsync()
    {
        (BubblewrapDecision decision, _) = await DecideWithTrustedStandInAsync(exitCode: 1);

        Assert.False(decision.TryGetPath(out _, out string? refusal));
        Assert.Equal(ProbeFailed, refusal);
        Assert.True(File.Exists(Marker), "the premise: the probe started the stand-in");
    }

    // The control of the failing probe: the same stand-in exiting 0 is available and answered by its full path, with the
    // resolved setpriv, unshare and pasta beside it (#1438 part b).
    [Fact]
    public async Task APassingProbe_GivesTheResolvedPathAsync()
    {
        (BubblewrapDecision decision, string planted) = await DecideWithTrustedStandInAsync(exitCode: 0);

        Assert.True(decision.TryGetPath(out string? path, out string? refusal));
        Assert.Equal(planted, path);
        Assert.Null(refusal);
        Assert.Equal(new RestoreNetworkPrograms(Path.Combine(Bin, "setpriv"), Path.Combine(Bin, "unshare"), Path.Combine(Bin, "pasta")), decision.Network);
        Assert.True(File.Exists(Path.Combine(_root, "setpriv-ran")), "the premise: the restore-network probe started the chain");
    }

    // #1438 part b, fail closed: with no setpriv, no unshare or no pasta on a trusted PATH entry the decision is a refusal
    // naming the program and the packages that supply them, made before any probe starts bwrap. The programs are judged in
    // the chain's order (setpriv, unshare, pasta): with two missing, the earlier one is named - unshare before pasta, and
    // setpriv before unshare.
    [Theory]
    [InlineData("setpriv", "unshare pasta")]
    [InlineData("unshare", "setpriv pasta")]
    [InlineData("pasta", "setpriv unshare")]
    [InlineData("setpriv", "pasta")]
    [InlineData("unshare", "setpriv")]
    public async Task AMissingNetworkProgram_IsARefusalNamingTheFirstMissingInTheChainsOrderAsync(string missing, string present)
    {
        (BubblewrapDecision decision, _) = await DecideWithTrustedStandInAsync(exitCode: 0, chainExitCode: 0, present.Split(' '));

        Assert.False(decision.TryGetPath(out string? path, out string? refusal));
        Assert.Null(path);
        Assert.Null(decision.Network);
        Assert.Equal(
            $"{missing} is missing; the restore sandbox needs it for a network namespace of its own, and on Linux the gate does not restore without it (decision 0009, #1438): {Passt}",
            refusal);
        Assert.False(File.Exists(Marker), "bwrap was probed after the network programs were refused");
    }

    // #1438 part b: a network program the ownership check refuses (the seam answers it user-owned, everything else
    // root-owned) is the check's own refusal behind the program's name, naming the planted path and the packages; nothing is
    // started.
    [Theory]
    [InlineData("setpriv")]
    [InlineData("unshare")]
    [InlineData("pasta")]
    public async Task ANetworkProgramTheOwnershipCheckRefuses_IsItsRefusalAndNothingRunsAsync(string untrusted)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the probe runs on Linux only");
        _ = PlantBwrap(exitCode: 0);
        foreach (string program in (string[])["setpriv", "unshare", "pasta"])
        {
            _ = PlantProgram(program, exitCode: 0);
        }

        string refused = Path.Combine(Bin, untrusted);
        ProcessStateScope.SetPath(Bin);
        SandboxProgramTrust.OwnershipRead = path => string.Equals(path, refused, StringComparison.Ordinal) ? (Uid: 1000u, Mode: 0u) : (Uid: 0u, Mode: 0u);

        BubblewrapDecision decision = await BuildSandboxProbe.ResolveAvailableAsync(Repository, Token);

        Assert.False(decision.TryGetPath(out _, out string? refusal));
        Assert.StartsWith($"{untrusted} (the restores' network program, #1438): ", refusal, StringComparison.Ordinal);
        Assert.Contains(refused, refusal, StringComparison.Ordinal);
        Assert.EndsWith("; " + Passt, refusal, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker), $"bwrap was probed after {untrusted} was refused");
        Assert.False(File.Exists(Path.Combine(_root, "setpriv-ran")), $"the chain was started after {untrusted} was refused");
    }

    // #1438 part b: a trusted chain whose restore-network probe fails (setpriv exits 1) is the chain's refusal, naming
    // passt; the bwrap probe before it passed.
    [Fact]
    public async Task AFailedRestoreNetworkProbe_IsTheChainsRefusalAsync()
    {
        (BubblewrapDecision decision, _) = await DecideWithTrustedStandInAsync(exitCode: 0, chainExitCode: 1);

        Assert.False(decision.TryGetPath(out _, out string? refusal));
        Assert.Null(decision.Network);
        Assert.Equal(
            "the restore's sandbox chain (setpriv, unshare, pasta and bwrap) did not start or did not answer its probe; on Linux the gate does not restore without a network namespace of its own (decision 0009, #1438): " + Passt,
            refusal);
        Assert.True(File.Exists(Marker), "the premise: the bwrap probe ran first");
        Assert.True(File.Exists(Path.Combine(_root, "setpriv-ran")), "the premise: the restore-network probe started the chain");
    }

    // The host's own bwrap, where it is trusted and works: its resolved full path.
    [Fact]
    public async Task TheHostsBwrap_GivesItsPathAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the probe runs on Linux only");
        ProcessStateScope.SetPath(_hostPath.Split(Path.PathSeparator));
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(Repository);
        RestoreNetworkPrograms? network = null;
        bool hostBwrapWorks = resolution is { Refused: null, Path: not null }
            && await BuildSandboxProbe.IsAvailableAsync(resolution.Path, BuildSandboxProbe.ProbeTimeout, Token)
            && BuildSandboxProbe.TryResolveRestoreNetwork(Repository, out network, out _)
            && await BuildSandboxProbe.IsRestoreNetworkAvailableAsync(resolution.Path, network, BuildSandboxProbe.ProbeTimeout, Token);
        Assert.SkipUnless(hostBwrapWorks, "bwrap, setpriv, unshare or pasta is not on a trusted PATH entry of this host, or user namespaces are blocked on it");

        BubblewrapDecision decision = await BuildSandboxProbe.ResolveAvailableAsync(Repository, Token);

        Assert.True(decision.TryGetPath(out string? path, out string? refusal));
        Assert.Equal(resolution.Path, path);
        Assert.Null(refusal);
        Assert.Equal(network, decision.Network);
    }
}
