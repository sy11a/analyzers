using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1369 S4-1a: <see cref="ToolRestoreRun"/>, the tool restore of #1369 S3-1 moved into the gate from the arch's RestoreRunner
/// so that sy11a-arch and sy11a-test restore through one code path. The argument list is the arch's (restore, the target,
/// -nologo, -noAutoResponse, -nodeReuse:false), then one escaped <c>-p:</c> switch per property in ordinal order;
/// <see cref="ToolRestoreRun.DecideWithPackagesAsync"/> answers a refused host packages root as the decision's refusal and
/// creates no run folder; <see cref="ToolRestoreRun.RunAsync"/> refuses a bwrap without its network programs or its packages
/// before anything is started or created, and leaves no run directory of the request's prefix behind after a sandboxed run
/// that succeeded or failed. Each row points <c>HOME</c> at a home of its own (with its <c>~/.nuget/packages</c>, the host
/// root), <c>TMPDIR</c> at a folder of its own under /tmp (beside a test-owned <c>HOME</c> the gate admits no other temp
/// folder, #1422; WarmHomeEnvironment of the arch rows does the same) and clears <c>NUGET_PACKAGES</c> and
/// <c>XDG_CACHE_HOME</c>; all four are process wide and put back. Linux only (decision 0009); the real-bwrap rows skip on a host
/// without a trusted, working bwrap, setpriv, unshare and pasta. Vacuity: a refactor, the rows pass on the arch's code before
/// the move by design; on the base commit <c>ToolRestoreRun</c> does not exist (the class does not compile).
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolRestoreRunTests : IDisposable
{
    private const string Target = "/repo/src/app/app.csproj";

    private const string RunPrefix = "sy11a-gate-restore-run-";

    private const string PackagesPrefix = "sy11a-gate-run-packages-";

    private const string NoBwrap = "no trusted, working bwrap, setpriv, unshare and pasta on this host";

    private readonly ProcessStateScope _state = new("HOME", "TMPDIR", "NUGET_PACKAGES", "XDG_CACHE_HOME");

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-tool-restore-run-").FullName);

    private readonly string _tmp = Directory.CreateDirectory(Path.Combine("/tmp", "sy11a-tool-restore-run-tmp-" + Guid.NewGuid().ToString("N"))).FullName;

    public ToolRestoreRunTests()
    {
        Environment.SetEnvironmentVariable("HOME", Folder("home"));
        _ = Folder(Path.Combine("home", ".nuget", "packages"));
        Environment.SetEnvironmentVariable("TMPDIR", _tmp);
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", value: null);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", value: null);
    }

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_root);
        PlantedGit.RemoveQuietly(_tmp);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Repository => Folder("repo");

    private string Folder(string relative) => Directory.CreateDirectory(Path.Combine(_root, relative)).FullName;

    private static void SkipUnlessLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");

    // The folders in the row's TMPDIR whose names start with `prefix`.
    private IEnumerable<string> FoldersOf(string prefix) => Directory.EnumerateDirectories(_tmp, prefix + "*");

    // One restore request of the row: `dotnet` started with `arguments` in the row's repository, the run directory named
    // RunPrefix, the running tool's own directory bound read-only as the arch binds it.
    private ToolRestoreRequest Request(string dotnet, IReadOnlyList<string> arguments, string? bubblewrap, RestoreNetworkPrograms? network, ToolPackages? packages)
        => new(dotnet, arguments, Repository, Repository, AppContext.BaseDirectory, Workspace: null, RunPrefix, "sy11a-gate-tests: the restore runs unsandboxed", bubblewrap, network, packages);

    // The properties of an argument row: "none" is no dictionary, "empty" an empty one, otherwise `Name=Value` pairs split on
    // '|' (the value may hold '=', ';', ',' and '%'), in the given order.
    private static Dictionary<string, string>? PropertiesOf(string properties)
    {
        if (string.Equals(properties, "none", StringComparison.Ordinal))
        {
            return null;
        }

        return string.Equals(properties, "empty", StringComparison.Ordinal)
            ? [with(StringComparer.Ordinal)]
            : properties.Split('|').Select(static pair => pair.Split('=', 2)).ToDictionary(static pair => pair[0], static pair => pair[1], StringComparer.Ordinal);
    }

    // #1369 S4-1a: without properties the list is the arch's restore list (and sy11a-test's, TestBuild); each property adds one
    // `-p:` switch after it, in ordinal order of the names, its value escaped ('%' first, then ';' and ','), so a value like
    // "x;NoWarn=CA1822", "x,y" or "100%" stays one switch and never smuggles another property onto the command line.
    [Theory]
    [InlineData("none")]
    [InlineData("empty")]
    [InlineData("Version=x;NoWarn=CA1822", "-p:Version=x%3BNoWarn=CA1822")]
    [InlineData("Version=x,y", "-p:Version=x%2Cy")]
    [InlineData("Version=100%", "-p:Version=100%25")]
    [InlineData("b=2|Configuration=Release|A=1", "-p:A=1", "-p:Configuration=Release", "-p:b=2")]
    public void Arguments_AreTheArchRestoreListThenOneEscapedSwitchPerPropertyInOrdinalOrder(string properties, params string[] switches)
    {
        string[] expected = ["restore", Target, "-nologo", "-noAutoResponse", "-nodeReuse:false", .. switches];

        IReadOnlyList<string> arguments = ToolRestoreRun.Arguments(Target, PropertiesOf(properties));

        Assert.Equal(expected, arguments, StringComparer.Ordinal);
    }

    // #1369 S4-1a: a host packages root ForRun refuses (here NUGET_PACKAGES names the file system root, which the host-root
    // probe reports as is) is the decision's refusal with ForRun's exact words, the decision keeps its bwrap, there are no
    // packages, and no run folder of the given prefix is created.
    [Fact]
    public async Task DecideWithPackages_ARefusedHostRoot_IsTheDecisionsRefusal_AndCreatesNoRunFolderAsync()
    {
        SkipUnlessLinux();
        string expected = Assert.Throws<BuildSandboxException>(() => ToolPackages.ForRun("/", PackagesPrefix)).Message;
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", "/");

        (ToolSandboxDecision decision, ToolPackages? packages) = await ToolRestoreRun.DecideWithPackagesAsync(Repository, PackagesPrefix, ToolPackages.ArchSandboxes, Token);

        Assert.SkipWhen(decision.BubblewrapPath is null, NoBwrap);
        Assert.Equal(expected, decision.Refusal);
        Assert.Null(packages);
        Assert.Empty(FoldersOf(PackagesPrefix));
    }

    // #1369 S4-1b (PR #1520's first review): the decision's cancel/throw path. Called with a token that is already cancelled,
    // DecideWithPackagesAsync throws the OperationCanceledException of the decision (after it awaited the host-root probe it
    // started beside it), and no run folder of the prefix is created: ForRun never runs. The row first decides once with the
    // test's own token, so a host whose decision answers without a probe (no bwrap) skips instead of passing vacuously.
    // Vacuity: on 3f0d7ebe1 the path is the same code, so the row passes there by design; it fails on a decision that answers a
    // cancelled probe with a refusal or packages instead of the throw, or that creates the run folder before the decision.
    [Fact]
    public async Task DecideWithPackages_WithACancelledToken_ThrowsTheCancellation_AndCreatesNoRunFolderAsync()
    {
        SkipUnlessLinux();
        (ToolSandboxDecision probe, ToolPackages? probePackages) = await ToolRestoreRun.DecideWithPackagesAsync(Repository, PackagesPrefix, ToolPackages.ArchSandboxes, Token);
        ToolRestoreRun.DeleteRunFolder(probePackages);
        Assert.SkipWhen(probe.BubblewrapPath is null, NoBwrap);
        Assert.Empty(FoldersOf(PackagesPrefix));
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await ToolRestoreRun.DecideWithPackagesAsync(Repository, PackagesPrefix, ToolPackages.ArchSandboxes, cancelled.Token));

        Assert.Empty(FoldersOf(PackagesPrefix));
    }

    // #1438 part b, #1369 S4-1a: a decision with a bwrap but without the restore's network programs is refused with the
    // missing-network text, and one without the run's packages with its own text - before anything runs: the stand-in dotnet
    // is never started, no run directory is created and the run folder stays empty. #1369 S4-1b (the review's minor 1): on the
    // sandboxed platform a request without a bwrap is refused the same way, never answered by a restore on the host. Vacuity:
    // the "bubblewrap" row fails on 53b149a64^ (the request without a bwrap ran the stand-in dotnet unsandboxed).
    [Theory]
    [InlineData("network")]
    [InlineData("packages")]
    [InlineData("bubblewrap")]
    public async Task RunAsync_WithoutTheNetworkProgramsOrThePackages_IsRefused_AndNothingIsStartedOrCreatedAsync(string missing)
    {
        SkipUnlessLinux();
        string marker = Path.Combine(_root, "started");
        string dotnet = Path.Combine(Folder("dotnet"), "dotnet");
        await File.WriteAllTextAsync(dotnet, "#!/bin/sh\necho started > '" + marker + "'\n", Token);
        File.SetUnixFileMode(dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string runFolder = Folder("run-packages");
        RestoreNetworkPrograms? network = missing is "network" ? null : ToolPlanFixture.AnyNetwork;
        ToolPackages? packages = missing is "packages" ? null : new ToolPackages(runFolder, Folder("host-packages"));
        string? bubblewrap = missing is "bubblewrap" ? null : ToolPlanFixture.AnyBubblewrap;

        ToolRestoreResult result = await ToolRestoreRun.RunAsync(Request(dotnet, ToolRestoreRun.Arguments(Target, globalProperties: null), bubblewrap, network, packages), Token);

        Assert.Null(result.Process);
        string expected = missing switch
        {
            "network" => RestoreNetwork.MissingProgramsMessage,
            "packages" => "the sandboxed restore has no packages folder of its run",
            _ => "the sandbox decision carries no bubblewrap for the restore; on Linux the gate does not restore without its sandbox (decision 0009, #1369)",
        };
        Assert.Equal(expected, result.SandboxRefusal);
        Assert.False(File.Exists(marker), "the refused restore started the dotnet");
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tmp));
        Assert.Empty(Directory.EnumerateFileSystemEntries(runFolder));
    }

    // #1369 S4-1a: a sandboxed run under the real decision and packages (DecideWithPackagesAsync) leaves no run directory of the
    // request's prefix behind, after a run that succeeded (the restore of a project with no package references, exit 0; BuildProcess appends
    // -nodeReuse:false to every run, so a bare `dotnet --version` cannot stand in) and after one that failed (the restore
    // of a project that is not there, a non-zero exit); both are processes that ran, not refusals. DeleteRunFolder then removes
    // the run's packages folder.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_LeavesNoRunDirectoryOfTheRequestsPrefix_AfterASuccessAndAfterAFailureAsync(bool succeeds)
    {
        SkipUnlessLinux();
        (ToolSandboxDecision decision, ToolPackages? packages) = await ToolRestoreRun.DecideWithPackagesAsync(Repository, PackagesPrefix, ToolPackages.ArchSandboxes, Token);
        try
        {
            Assert.SkipUnless(decision is { BubblewrapPath: not null, Network: not null, Refusal: null } && packages is not null, NoBwrap);
            string project = Path.Combine(Repository, succeeds ? "ok.csproj" : "missing.csproj");
            if (succeeds)
            {
                await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>", Token);
            }

            IReadOnlyList<string> arguments = ToolRestoreRun.Arguments(project, globalProperties: null);

            ToolRestoreResult result = await ToolRestoreRun.RunAsync(Request(DotnetHost.Resolve(), arguments, decision.BubblewrapPath, decision.Network, packages), Token);

            Assert.Null(result.SandboxRefusal);
            BuildProcessResult process = Assert.IsType<BuildProcessResult>(result.Process);
            Assert.True(succeeds == (process.ExitCode is 0), process.Output);
            Assert.Empty(FoldersOf(RunPrefix));
        }
        finally
        {
            ToolRestoreRun.DeleteRunFolder(packages);
        }

        Assert.Empty(FoldersOf(PackagesPrefix));
    }
}
