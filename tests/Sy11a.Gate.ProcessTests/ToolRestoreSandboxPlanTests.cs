using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The restore sandbox of a tool whose later steps read the restore's output on the host (#1369, <see cref="ToolRestoreSandbox"/>):
/// read-only the real <c>$HOME</c>, the real directory of the trusted dotnet and the host packages root (NuGet's fallback folder,
/// <see cref="ToolPackages.HostRoot"/>, #1369 S3) and the tool's own directory (#1369 S3-2), writable exactly the repository, the run directory and the run's packages folder
/// (<see cref="ToolPackages.RunFolder"/>), no gate-owned <c>~/.cache/sy11a-arch</c> folder anywhere, and a <see cref="RestoreHome"/> whose only throwaways are the per-run
/// <c>~/.dotnet</c> and, on a cold home, <c>~/.nuget</c> (<see cref="ToolRestoreHome"/>; the real <c>~/.nuget/packages</c> stays
/// read-only); the run directory's <c>http-cache</c> is created. A writable root that is or
/// contains <c>$HOME</c>, and a dotnet directory that does not resolve or is a file system root, are refused. The rows point
/// <c>HOME</c> at a fixture home; it is process wide and is put back. Vacuity of #1369 S3-2: the bind row
/// (<c>ThePlan_BindsTheHomeTheSdkTheHostRootAndTheToolReadOnly_AndTheRepositoryRunDirectoryAndRunFolderWritable</c>) fails on
/// the base, the S3-1 head fix/arch-run-packages (844daf240), at compile level: <see cref="ToolRestoreSandbox.Plan"/> takes no
/// tool directory there, and the base restore bound none (behaviourally, its read-only list ends at the host root). The tool
/// directory's own refusals in the restore are <c>ToolGateToolFoldersPlanTests</c>'.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolRestoreSandboxPlanTests : IDisposable
{
    // Any path: the plan stamps the bwrap it is given, it never resolves one.
    private const string AnyBubblewrap = "/usr/bin/bwrap";

    // Any paths: the plan stamps the network programs it is given (#1438 part b), it never resolves them.
    private static readonly RestoreNetworkPrograms _network = new("/opt/net/setpriv", "/opt/net/unshare", "/opt/net/pasta");

    private readonly ProcessStateScope _state = new("HOME");

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-tool-restore-plan-").FullName);

    private readonly string _home;

    private readonly string _repository;

    private readonly string _run;

    private readonly string _sdk;

    private readonly string _tool;

    private readonly ToolPackages _packages;

    public ToolRestoreSandboxPlanTests()
    {
        _home = Made("home");
        _repository = Made("repo");
        _run = Made("run");
        _sdk = Made("dotnet");
        _tool = Made("tool");
        File.WriteAllText(Path.Combine(_sdk, "dotnet"), "stand-in");
        // The run folder exists (ToolPackages.ForRun creates it before the plan); the host root is missing until the plan
        // creates it, so a refused plan that leaves none created nothing.
        _packages = new ToolPackages(Made("run-packages"), Path.Combine(_root, "host-packages"));
        Environment.SetEnvironmentVariable("HOME", _home);
    }

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_root);
    }

    private string Made(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private string Dotnet => Path.Combine(_sdk, "dotnet");

    private BuildSandbox Plan(string? repository = null, string? run = null, string? dotnet = null, ToolPackages? packages = null)
        => ToolRestoreSandbox.Plan(AnyBubblewrap, _network, repository ?? _repository, run ?? _run, dotnet ?? Dotnet, packages ?? _packages, _tool, workspace: null);

    private string CoveringMessage(string root, string what)
        => $"sandbox writable root {root} ({what}) is $HOME ({_home}) or contains it; the restore sandbox cannot keep $HOME read-only (decision 0009, #962)";

    // #1369 S3: writable exactly the repository, the run directory and the run's packages folder; the host packages root is
    // read-only, after the home and the SDK, and the tool directory last (#1369 S3-2). On the S3 base commit the writable list held the gate-owned packages folder and its
    // NuGet scratch, and no host root was bound (ToolPackages had neither RunFolder nor HostRoot: the row does not compile).
    [Fact]
    public void ThePlan_BindsTheHomeTheSdkTheHostRootAndTheToolReadOnly_AndTheRepositoryRunDirectoryAndRunFolderWritable()
    {
        BuildSandbox sandbox = Plan();

        Assert.Equal([_home, _sdk, _packages.HostRoot, _tool], sandbox.ReadOnlyPaths);
        Assert.Equal([_repository, _run, _packages.RunFolder], sandbox.WritablePaths);
        Assert.Equal(AnyBubblewrap, sandbox.BubblewrapPath);
    }

    // #1437, #1438 part b: the tool's restore fetches from NuGet, so its plan names a network of its own - the given setpriv,
    // unshare and pasta, and the resolv.conf it wrote into the run directory (pasta's forwarder and nothing else) - and the argument
    // list carries no --unshare-net but maps the user back and binds that resolv.conf; the workspace load after it
    // (ToolLoadSandbox) has no network at all.
    [Fact]
    public void ThePlan_HasItsOwnNetwork_WithTheGivenProgramsAndTheRunDirectorysResolvConf()
    {
        BuildSandbox sandbox = Plan();

        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, _repository, Dotnet, ["restore"])];

        RestoreNetwork network = Assert.IsType<RestoreNetwork>(sandbox.OwnNetwork);
        Assert.Equal(new RestoreNetwork(_network.SetprivPath, _network.UnsharePath, _network.PastaPath, Path.Combine(_run, "resolv.conf")), network);
        Assert.Equal(RestoreNetwork.ResolvConfContent, File.ReadAllText(network.ResolvConfPath));
        Assert.DoesNotContain("--unshare-net", arguments, StringComparer.Ordinal);
        Assert.Equal(["--unshare-pid", "--unshare-ipc", "--unshare-user"], arguments.GetRange(0, 3));
        int mount = arguments.IndexOf(BuildSandboxArguments.ResolvConfDestination());
        Assert.True(mount >= 2, "the resolv.conf is not bound at " + BuildSandboxArguments.ResolvConfDestination());
        Assert.Equal(["--ro-bind", network.ResolvConfPath], arguments.GetRange(mount - 2, 2));
        Assert.Equal(_network.SetprivPath, BuildSandboxArguments.Command(sandbox, arguments).Program);
    }

    // #1438 part b: the run directory is writable to a restore, so a link planted at <run>/resolv.conf is replaced by the
    // plan's own file, never followed into the file it points to.
    [Fact]
    public void ThePlan_ALinkPlantedAtTheResolvConf_IsReplacedNotFollowed()
    {
        string victim = Path.Combine(_root, "victim.txt");
        File.WriteAllText(victim, "the user's file");
        _ = File.CreateSymbolicLink(Path.Combine(_run, "resolv.conf"), victim);

        BuildSandbox sandbox = Plan();

        Assert.Equal("the user's file", File.ReadAllText(victim));
        string resolvConf = sandbox.OwnNetwork!.ResolvConfPath;
        Assert.Null(new FileInfo(resolvConf).LinkTarget);
        Assert.Equal(RestoreNetwork.ResolvConfContent, File.ReadAllText(resolvConf));
    }

    // The cold-home throwaways (ToolRestoreHome): an empty per-run ~/.dotnet always (the CLI's per-SDK first-run sentinels),
    // and ~/.nuget only when it is cold (no ~/.nuget/NuGet/NuGet.Config), under <run>/restore-home; the real ~/.nuget/packages
    // and the rest of $HOME stay read-only, and no writable root of the plan lies under the home.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePlan_CarriesADotnetThrowaway_AndANuGetThrowawayOnlyWhenTheHomeIsCold(bool warm)
    {
        _ = Directory.CreateDirectory(Path.Combine(_home, ".nuget", "packages"));
        if (warm)
        {
            string config = Directory.CreateDirectory(Path.Combine(_home, ".nuget", "NuGet")).FullName;
            File.WriteAllText(Path.Combine(config, "NuGet.Config"), "<configuration />\n");
        }

        BuildSandbox sandbox = Plan();

        RestoreHome home = Assert.IsType<RestoreHome>(sandbox.RestoreHome);
        string throwawayRoot = Path.Combine(_run, "restore-home");
        ThrowawayBind dotnet = new(Path.Combine(throwawayRoot, ".dotnet"), Path.Combine(_home, ".dotnet"));
        ThrowawayBind nuget = new(Path.Combine(throwawayRoot, ".nuget"), Path.Combine(_home, ".nuget"));
        ThrowawayBind[] expected = warm ? [dotnet] : [dotnet, nuget];
        Assert.Equal(expected, home.ThrowawayBinds);
        Assert.All(home.ThrowawayBinds, bind => Assert.Empty(Directory.EnumerateFileSystemEntries(bind.Source)));
        Assert.True(Directory.Exists(dotnet.Destination), "the ~/.dotnet mount point was not created");

        // Every other member at its default: no packages throwaway, no writable home root, no http-cache cover.
        Assert.Equal(new RestoreHome(_home, home.ThrowawayBinds, ThrowawayRoot: throwawayRoot), home);
        Assert.Null(sandbox.ReadOnlyThrowawayBinds);
        Assert.DoesNotContain(sandbox.WritablePaths, path => path.StartsWith(_home + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    // The plan hands ToolRestoreHome its writable roots: a repository inside a cold ~/.nuget would be covered by the
    // throwaway, and is refused before any mount point is created in the home.
    [Fact]
    public void ARepositoryInsideAColdNuGet_IsRefused()
    {
        string repository = Directory.CreateDirectory(Path.Combine(_home, ".nuget", "repo")).FullName;

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Plan(repository: repository));

        Assert.StartsWith($"the restore sandbox's writable root {repository} lies inside the throwaway destination {Path.Combine(_home, ".nuget")};", refusal.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_home, ".dotnet")), "a mount point was created for a refused plan");
        Assert.False(Directory.Exists(Path.Combine(_run, "restore-home")));
    }

    [Fact]
    public void ThePlan_CreatesTheRunDirectorysHttpCache()
    {
        string cache = ToolRestoreSandbox.HttpCacheDirectory(_run);
        Assert.Equal(Path.Combine(_run, "http-cache"), cache);
        Assert.False(Directory.Exists(cache));

        _ = Plan();

        Assert.True(Directory.Exists(cache));
    }

    // A run directory that cannot hold the http-cache (a regular file in its place) is a refusal naming the folder (#1384), not
    // an unhandled IOException; the file stays as it was.
    [Fact]
    public void ARunDirectoryThatCannotHoldTheHttpCache_IsRefusedNamingIt()
    {
        string cache = ToolRestoreSandbox.HttpCacheDirectory(_run);
        File.WriteAllText(cache, "not a folder");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Plan());

        Assert.StartsWith($"the NuGet HTTP cache folder {cache} cannot be created: ", refusal.Message, StringComparison.Ordinal);
        Assert.EndsWith("; the restore sandbox has nowhere writable for it (decision 0009, #1384)", refusal.Message, StringComparison.Ordinal);
        Assert.Equal("not a folder", File.ReadAllText(cache));
    }

    // The SDK directory is bound by its real path: a read-only bind of a linked spelling would leave the real SDK writable.
    [Fact]
    public void TheSdkDirectory_IsBoundByItsRealPath()
    {
        string linked = Path.Combine(_root, "linked-dotnet");
        _ = Directory.CreateSymbolicLink(linked, _sdk);

        BuildSandbox sandbox = Plan(dotnet: Path.Combine(linked, "dotnet"));

        Assert.Equal(_sdk, sandbox.ReadOnlyPaths[1]);
    }

    // Each writable root, as $HOME itself or as its parent, is refused naming the root and its role.
    [Theory]
    [InlineData("the repository", true)]
    [InlineData("the repository", false)]
    [InlineData("the run directory", true)]
    [InlineData("the run directory", false)]
    [InlineData("the run's packages folder", true)]
    [InlineData("the run's packages folder", false)]
    public void AWritableRootThatIsOrContainsTheHome_IsRefused(string what, bool isTheHome)
    {
        string root = isTheHome ? _home : _root;

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => what switch
        {
            "the repository" => Plan(repository: root),
            "the run directory" => Plan(run: root),
            _ => Plan(packages: _packages with { RunFolder = root }),
        });

        Assert.Equal(CoveringMessage(root, what), refusal.Message);
    }

    // A repository linked to the home's parent covers it under the real spelling.
    [Fact]
    public void ARepositoryLinkedToTheHomesParent_IsRefused()
    {
        string linked = Path.Combine(_root, "repo-link");
        _ = Directory.CreateSymbolicLink(linked, _root);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Plan(repository: linked));

        Assert.Equal(CoveringMessage(linked, "the repository"), refusal.Message);
    }

    // The trusted dotnet's directory is a link cycle: it cannot be resolved, so the SDK cannot be kept read-only.
    [Fact]
    public void AnSdkDirectoryThatDoesNotResolve_IsRefused()
    {
        string loop = Path.Combine(_root, "loop");
        _ = Directory.CreateSymbolicLink(loop, loop);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Plan(dotnet: Path.Combine(loop, "dotnet")));

        Assert.Equal(
            $"the trusted dotnet's directory ({loop}) cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the restore sandbox cannot keep the SDK read-only (decision 0009, #1369)",
            refusal.Message);
    }

    [Fact]
    public void AnSdkDirectoryThatIsAFileSystemRoot_IsRefused()
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Plan(dotnet: "/dotnet"));

        Assert.Equal(
            "the trusted dotnet's directory / is a file system root; the restore sandbox cannot bind it read-only without closing the repository (decision 0009, #1369)",
            refusal.Message);
    }

    // #1369 S3: the plan names no gate-owned, persistent packages folder - no `~/.cache/sy11a-arch` path and no NuGet scratch
    // in its binds, its pins or its bwrap arguments - and creates none under the home. On the base commit the plan bound
    // `<cache>/sy11a-arch/packages` and `<cache>/sy11a-arch/nuget-scratch` writable.
    [Fact]
    public void ThePlan_NamesNoGateOwnedPackagesFolderAnywhere()
    {
        BuildSandbox sandbox = Plan();

        List<string> named = [.. BuildSandboxArguments.Build(sandbox, _repository, Dotnet, ["restore"]), .. (sandbox.PinnedRoots ?? []).Select(pin => pin.Path)];
        string retired = Path.Combine(".cache", "sy11a-arch");
        Assert.DoesNotContain(named, argument => argument.Contains(retired, StringComparison.Ordinal) || argument.Contains("nuget-scratch", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(_home, ".cache")), "the plan created a cache folder under the home");
        Assert.Contains(_packages.RunFolder, named, StringComparer.Ordinal);
    }

    // A plan refused on a path (a writable root covering the home, an SDK directory that does not resolve or is a file system
    // root, an unset home) creates nothing: no host packages root, no http-cache in the run directory.
    [Theory]
    [InlineData("covering")]
    [InlineData("unresolvable")]
    [InlineData("root")]
    [InlineData("no home")]
    public void ARefusedPlan_CreatesNoHostRootAndNoHttpCache(string refusal)
    {
        string loop = Path.Combine(_root, "loop");
        _ = Directory.CreateSymbolicLink(loop, loop);
        if (refusal is "no home")
        {
            Environment.SetEnvironmentVariable("HOME", value: null);
        }

        _ = Assert.Throws<BuildSandboxException>(() => refusal switch
        {
            "covering" => Plan(repository: _home),
            "unresolvable" => Plan(dotnet: Path.Combine(loop, "dotnet")),
            "root" => Plan(dotnet: "/dotnet"),
            _ => Plan(),
        });

        Assert.False(Directory.Exists(_packages.HostRoot), "a refused plan created the host packages root");
        Assert.False(Directory.Exists(ToolRestoreSandbox.HttpCacheDirectory(_run)));
    }

    // The home is checked before anything else: a plan under a HOME that is not set refuses with the guard's words.
    [Fact]
    public void AnUnsetHome_IsRefusedBeforeThePlan()
    {
        Environment.SetEnvironmentVariable("HOME", value: null);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Plan());

        Assert.Equal("$HOME is not set or not an absolute path; the restore sandbox cannot make it read-only (decision 0009, #962)", refusal.Message);
        Assert.False(Directory.Exists(ToolRestoreSandbox.HttpCacheDirectory(_run)));
    }
}
