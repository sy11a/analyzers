using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The restore plan's own soundness checks on its read-only list (<c>RequireHomePathsSound</c>, #962/#1033), driven through
/// <c>ForRestore</c>: the read-only path under test is the net-core root, placed under a fixture $HOME. A null home checks
/// nothing; a path under the home is link-checked; a path under the warm http-cache overlay must be held by the overlay's
/// lower layer; a path under the empty fallback throwaway is always refused; a path under any other throwaway must have
/// been materialized by the seed. Fixture directories only, no process-wide state.
/// </summary>
public sealed class RestoreHomePathsSoundTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-pathssound-").FullName;

    private readonly string _home;

    private readonly string _cache;

    // A real packages root outside the fixture home: the plan pins a packages root outside $HOME by its identity (#1417).
    private readonly string _packages;

    // The run directory, created: the restore plan writes its resolv.conf there (#1438 part b).
    private readonly string _run;

    // The fixture's folders under the temp root, each created: the home with its cache, the packages root, the run directory.
    public RestoreHomePathsSoundTests()
    {
        _home = Made("home");
        _cache = Made("home", "cache");
        _packages = Made("packages");
        _run = Made("run");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Made(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    // The build plan's null home binds no $HOME: nothing is checked, even for a path no home would accept.
    [Fact]
    public void ANullHome_ChecksNothing()
    {
        string netCore = Path.Combine(_home, "dotnet");

        BuildSandbox plan = PlanFor(netCore, home: null);

        Assert.Contains(netCore, plan.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.DoesNotContain(_home, plan.ReadOnlyPaths, StringComparer.Ordinal);
    }

    // The continuation arm: a plain read-only path under the home, no overlay, no throwaway - nothing is refused, the home
    // is bound first and the path follows.
    [Fact]
    public void AReadOnlyPathUnderTheHome_WithNoLinkAndNoThrowaway_IsKept()
    {
        string netCore = Directory.CreateDirectory(Path.Combine(_home, "dotnet")).FullName;
        RestoreHome home = new(_home, []);

        BuildSandbox plan = PlanFor(netCore, home);

        Assert.Equal(_home, plan.ReadOnlyPaths[0]);
        Assert.Contains(netCore, plan.ReadOnlyPaths, StringComparer.Ordinal);
    }

    // A read-only path outside the home, the overlay and every throwaway is none of the checks' business.
    [Fact]
    public void AReadOnlyPathOutsideEveryCover_IsKept()
    {
        string netCore = Made("elsewhere");
        RestoreHome home = new(
            _home,
            [new ThrowawayBind(Path.Combine(_root, "seed"), Path.Combine(_home, ".dotnet"))],
            HttpCacheThrowaway: new ThrowawayBind(Path.Combine(_root, "empty"), Path.Combine(_home, "fallback")),
            HttpCacheOverlay: new ThrowawayBind(_cache, _cache));

        AssertKept(netCore, home);
    }

    // M-2: a link on a component below the home down to the read-only path is the SY-SANDBOX fail-closed shape.
    [Fact]
    public void AReadOnlyPathThroughALinkUnderTheHome_IsRefused()
    {
        string target = Made("link-target");
        _ = Directory.CreateSymbolicLink(Path.Combine(_home, "link"), target);
        RestoreHome home = new(_home, []);

        BuildSandboxException refused = RefusedFor(Path.Combine(_home, "link", "dotnet"), home);

        Assert.Contains("passes through a link", refused.Message, StringComparison.Ordinal);
    }

    // The overlay shape serves only what its lower layer holds: a directory there keeps the path.
    [Fact]
    public void AReadOnlyPathUnderTheOverlay_HeldAsADirectoryByTheLowerLayer_IsKept()
    {
        string cache = _cache;
        _ = Directory.CreateDirectory(Path.Combine(cache, "sdk"));
        RestoreHome home = OverlayHome();
        string netCore = Path.Combine(cache, "sdk");

        AssertKept(netCore, home);
    }

    // The File.Exists half of SeededExists: a file in the lower layer holds the path as well.
    [Fact]
    public void AReadOnlyPathUnderTheOverlay_HeldAsAFileByTheLowerLayer_IsKept()
    {
        string cache = _cache;
        File.WriteAllText(Path.Combine(cache, "entry.dat"), "bytes");
        RestoreHome home = OverlayHome();
        string netCore = Path.Combine(cache, "entry.dat");

        AssertKept(netCore, home);
    }

    // The overlay's own destination is its lower layer's root, which always exists.
    [Fact]
    public void TheOverlayDestinationItself_IsKept()
    {
        string cache = _cache;
        RestoreHome home = OverlayHome();

        AssertKept(cache, home);
    }

    // #1065 item 6, the overlay arm: a path the lower layer does not hold would fail bwrap at start time (SY-BUILD); the plan
    // names it first as SY-SANDBOX.
    [Fact]
    public void AReadOnlyPathUnderTheOverlay_TheLowerLayerDoesNotHold_IsRefusedNamingThePath()
    {
        string cache = _cache;
        RestoreHome home = OverlayHome();
        string netCore = Path.Combine(cache, "missing");

        BuildSandboxException refused = RefusedNaming(netCore, home, "warm http-cache overlay");

        // netCore sits under the cache, so the refusal above already contains the cache's text; the message with the refused
        // path taken out must STILL name the lower layer, or the assertion would be implied, not proven.
        Assert.Contains(cache, refused.Message.Replace(netCore, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    // #1065 item 6, the fallback arm: the empty throwaway serves nothing, so a path under it is refused even when the
    // throwaway's source happens to hold the same tail.
    [Fact]
    public void AReadOnlyPathUnderTheEmptyFallbackThrowaway_IsAlwaysRefused()
    {
        string cache = Path.Combine(_home, "cache");
        string source = Made("empty");
        _ = Directory.CreateDirectory(Path.Combine(source, "sdk"));
        RestoreHome home = new(_home, [], HttpCacheThrowaway: new ThrowawayBind(source, cache));
        string netCore = Path.Combine(cache, "sdk");

        _ = RefusedNaming(netCore, home, "warm http-cache throwaway");
    }

    // m-6, the seeded arm: the seed materialized the path in the throwaway's source, so bwrap can mount it.
    [Fact]
    public void AReadOnlyPathUnderAThrowaway_TheSeedMaterialized_IsKept()
    {
        (RestoreHome home, string source, string dotnet) = ThrowawayHome(".dotnet", "seed");
        _ = Directory.CreateDirectory(Path.Combine(source, "sdk"));
        string netCore = Path.Combine(dotnet, "sdk");

        AssertKept(netCore, home);
    }

    // m-6, the refusing arm: the seed did not create the path, so the sandbox could not start - SY-SANDBOX names it instead.
    [Fact]
    public void AReadOnlyPathUnderAThrowaway_TheSeedDidNotMaterialize_IsRefusedNamingThePath()
    {
        (RestoreHome home, _, string dotnet) = ThrowawayHome(".dotnet", "seed");
        string netCore = Path.Combine(dotnet, "sdk");

        _ = RefusedNaming(netCore, home, "seed did not materialize");
    }

    // #1220 item 6 (m-6 of the PR #1075 review): a cold ~/.nuget whose packages folder holds the tool is refused, and the
    // refusal says how to warm the home.
    [Fact]
    public void AToolUnderAColdNuGetHomesThrowaway_IsRefusedSayingToRunAToolRestore()
    {
        (RestoreHome home, _, string nuget) = ThrowawayHome(".nuget", "seed-nuget");
        string tool = Path.Combine(nuget, "packages", "sy11a.lint", "1.0.0", "tools");

        _ = RefusedNaming(tool, home, "run `dotnet tool restore` once");
    }

    // The loop visits every throwaway: the first one does not cover the path, the second one does and lacks it.
    [Fact]
    public void ASecondThrowawayCoveringThePath_IsCheckedAfterAFirstThatDoesNot()
    {
        string other = Path.Combine(_home, ".nuget");
        string dotnet = Path.Combine(_home, ".dotnet");
        string otherSource = Made("seed-nuget");
        string dotnetSource = Made("seed-dotnet");
        RestoreHome home = new(_home, [new ThrowawayBind(otherSource, other), new ThrowawayBind(dotnetSource, dotnet)]);
        string netCore = Path.Combine(dotnet, "sdk");

        BuildSandboxException refused = RefusedFor(netCore, home);

        Assert.Contains(dotnetSource, refused.Message, StringComparison.Ordinal);
    }

    // The restore plan for a request whose net-core root is `netCoreRoot`, over the fixture's run directory with any network
    // programs (#1438 part b), and `home`.
    private BuildSandbox PlanFor(string netCoreRoot, RestoreHome? home)
        => BuildSandboxPlan.ForRestore(Request(netCoreRoot), _run, Bubblewrap, AnyRestoreNetwork.Programs, home);

    // The same plan, asserted to be refused.
    private BuildSandboxException RefusedFor(string netCoreRoot, RestoreHome home)
        => Assert.Throws<BuildSandboxException>(() => PlanFor(netCoreRoot, home));

    // The same plan, asserted to be refused with a message naming `netCoreRoot` and `reason`.
    private BuildSandboxException RefusedNaming(string netCoreRoot, RestoreHome home, string reason)
    {
        BuildSandboxException refused = RefusedFor(netCoreRoot, home);
        Assert.Contains(netCoreRoot, refused.Message, StringComparison.Ordinal);
        Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
        return refused;
    }

    // The fixture home with the warm http-cache overlay over its cache, and no throwaway.
    private RestoreHome OverlayHome() => new(_home, [], HttpCacheOverlay: new ThrowawayBind(_cache, _cache));

    // The read-only path is kept in the restore plan over `home`.
    private void AssertKept(string netCoreRoot, RestoreHome home)
        => Assert.Contains(netCoreRoot, PlanFor(netCoreRoot, home).ReadOnlyPaths, StringComparer.Ordinal);

    // The fixture home with one throwaway: its source <root>/<seedName>, created, over <home>/<destinationName>.
    private (RestoreHome Home, string Source, string Destination) ThrowawayHome(string destinationName, string seedName)
    {
        string destination = Path.Combine(_home, destinationName);
        string source = Made(seedName);
        return (new RestoreHome(_home, [new ThrowawayBind(source, destination)]), source, destination);
    }

    private BuildRequest Request(string netCoreRoot)
    {
        const string repo = "/work/repo";
        return BuildRequestBuilder.Full(
            repo,
            "/usr/share/dotnet/dotnet",
            new TrustRoots(_packages, netCoreRoot, sdkVersion: null, repo),
            target: repo + "/App.slnx",
            tempRoot: "/tmp/t",
            targetsPath: repo + "/bin/sy11a-lint.targets",
            workingDirectory: repo + "/src",
            selfPolicy: true);
    }
}
