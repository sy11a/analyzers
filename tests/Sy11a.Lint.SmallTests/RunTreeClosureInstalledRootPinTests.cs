using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1421, route 1, the plans' pins of the two read-only roots that hold the gate's trusted inputs (RunTreeClosure.For): the
/// SDK root (Trust.NetCoreRoot) and the tool directory (AppContext.BaseDirectory, not bound under --self-policy) are pinned,
/// beside the packages root, when the plan has a $HOME and the root lies outside the closed /tmp, the read-only $HOME and the
/// run tree. The pinned SDK root is the running runtime's own directory (a real directory outside /tmp and the fixture
/// home on every host, the test sandbox's included); the tool directory is the test's own. Controls: --self-policy pins no
/// tool directory, an SDK root under the home or under /tmp or missing at its spelling is not pinned, and a plan without a
/// $HOME pins neither. A missing SDK root ends in the argument builder's refusal, naming it. Fixture directories only; the
/// pin is Linux's.
/// </summary>
public sealed class RunTreeClosureInstalledRootPinTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    private const string TheBuild = "build";

    private const string TheRestore = "restore";

    private const string SdkRootWhat = "the SDK root";

    private const string ToolDirectoryWhat = "the tool directory";

    private const string UnderTheHome = "under the home";

    private const string UnderTmp = "under /tmp";

    private const string Missing = "missing";

    private readonly string _root = PathHelper.ResolveFinal(Directory.CreateTempSubdirectory("sy11a-installed-pin-").FullName)!;

    private readonly string _tmpSdk = Path.Combine("/tmp", "sy11a-installed-pin-sdk-" + Guid.NewGuid().ToString("N"));

    private string Home => Path.Combine(_root, "home");

    private string Repository => Path.Combine(_root, "repo");

    private string RunDirectory => Path.Combine(_root, "run");

    // The default packages root under the read-only $HOME: neither writable nor pinned, so only the roots under test are.
    private string HomePackages => Path.Combine(Home, ".nuget", "packages");

    // The running runtime's directory: a real directory outside /tmp and the fixture home.
    private static string RuntimeDirectory => Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(typeof(object).Assembly.Location)!);

    private static string ToolDirectory => Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));

    public RunTreeClosureInstalledRootPinTests()
    {
        _ = Directory.CreateDirectory(HomePackages);
        _ = Directory.CreateDirectory(Repository);
        _ = Directory.CreateDirectory(RunDirectory);
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        if (!Directory.Exists(_tmpSdk))
        {
            return;
        }

        Directory.Delete(_tmpSdk, recursive: true);
    }

    // The SDK root outside $HOME, /tmp and the run tree is pinned by both plans, with its device and inode, its name and the
    // remedy that names #1421.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void AnSdkRootOutsideTheHomeAndTmp_IsPinnedByBothPlans(string plan)
    {
        RequireLinux();
        RequireOutsideTmp(RuntimeDirectory);

        BuildSandbox sandbox = Plan(plan, Request(RuntimeDirectory, selfPolicy: true), new RestoreHome(Home, []));

        SandboxRootPin pin = Assert.Single(PinsNamed(sandbox, SdkRootWhat));
        SandboxRootPin expected = SandboxRootPin.Take(RuntimeDirectory, SdkRootWhat, "any");
        Assert.Equal((RuntimeDirectory, expected.Device, expected.Inode), (pin.Path, pin.Device, pin.Inode));
        Assert.Contains("install the SDK under the read-only $HOME", pin.Remedy, StringComparison.Ordinal);
        Assert.Contains("#1421", pin.Remedy, StringComparison.Ordinal);
    }

    // The tool directory (the test's own, outside the fixture home and /tmp) is pinned unless the run is --self-policy, which
    // does not bind it.
    [Theory]
    [InlineData(TheBuild, false)]
    [InlineData(TheRestore, false)]
    [InlineData(TheBuild, true)]
    [InlineData(TheRestore, true)]
    public void TheToolDirectory_IsPinnedUnlessTheRunIsSelfPolicy(string plan, bool selfPolicy)
    {
        RequireLinux();
        RequireOutsideTmp(ToolDirectory);
        string sdk = Directory.CreateDirectory(Path.Combine(Home, ".dotnet")).FullName;

        BuildSandbox sandbox = Plan(plan, Request(sdk, selfPolicy), new RestoreHome(Home, []));

        List<SandboxRootPin> pins = PinsNamed(sandbox, ToolDirectoryWhat);
        if (selfPolicy)
        {
            Assert.Empty(pins);
            return;
        }

        SandboxRootPin pin = Assert.Single(pins);
        SandboxRootPin expected = SandboxRootPin.Take(ToolDirectory, ToolDirectoryWhat, "any");
        Assert.Equal((ToolDirectory, expected.Device, expected.Inode), (pin.Path, pin.Device, pin.Inode));
        Assert.Contains("install the tool under the read-only $HOME", pin.Remedy, StringComparison.Ordinal);
    }

    // The controls: an SDK root under the read-only $HOME, under the closed /tmp, or missing at its spelling binds nothing
    // the plan must pin (a missing read-only root is the argument builder's refusal before any sandbox starts).
    [Theory]
    [InlineData(TheBuild, UnderTheHome)]
    [InlineData(TheRestore, UnderTheHome)]
    [InlineData(TheBuild, UnderTmp)]
    [InlineData(TheRestore, UnderTmp)]
    [InlineData(TheBuild, Missing)]
    [InlineData(TheRestore, Missing)]
    public void AnSdkRootUnderTheHomeUnderTmpOrMissing_IsNotPinned(string plan, string placement)
    {
        RequireLinux();
        string sdk = placement switch
        {
            UnderTheHome => Directory.CreateDirectory(Path.Combine(Home, ".dotnet")).FullName,
            UnderTmp => Directory.CreateDirectory(_tmpSdk).FullName,
            _ => Path.Combine(ToolDirectory, "no-such-sdk-" + Guid.NewGuid().ToString("N")),
        };

        BuildSandbox sandbox = Plan(plan, Request(sdk, selfPolicy: true), new RestoreHome(Home, []));

        Assert.Empty(PinsNamed(sandbox, SdkRootWhat));
        Assert.Contains(sdk, sandbox.ReadOnlyPaths, StringComparer.Ordinal);
    }

    // Minor 3 of the #1421 review: the SDK root missing at its spelling (outside the home and /tmp) gets no pin, and the plan
    // ends in the argument builder's refusal of the missing read-only root, naming it, before any sandbox starts (fail
    // closed) - the premise the unpinned missing root rests on (RunTreeClosure.InstalledRootPin).
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void AMissingSdkRoot_EndsInTheArgumentBuildersRefusal(string plan)
    {
        RequireLinux();
        RequireOutsideTmp(ToolDirectory);
        string sdk = Path.Combine(ToolDirectory, "no-such-sdk-" + Guid.NewGuid().ToString("N"));

        BuildSandbox sandbox = Plan(plan, Request(sdk, selfPolicy: true), new RestoreHome(Home, []));

        Assert.Empty(PinsNamed(sandbox, SdkRootWhat));
        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(sandbox, Repository, Path.Combine(sdk, "dotnet"), [plan]));
        Assert.StartsWith("sandbox read-only path does not exist: ", refused.Message, StringComparison.Ordinal);
        Assert.Contains(sdk, refused.Message, StringComparison.Ordinal);
    }

    // A plan without a $HOME (the probe, the sandbox decision's plan) binds nothing of the run and pins neither root.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void APlanWithoutAHome_PinsNeitherRoot(string plan)
    {
        RequireLinux();
        RequireOutsideTmp(RuntimeDirectory);

        BuildSandbox sandbox = Plan(plan, Request(RuntimeDirectory, selfPolicy: false), home: null);

        Assert.Empty(PinsNamed(sandbox, SdkRootWhat));
        Assert.Empty(PinsNamed(sandbox, ToolDirectoryWhat));
    }

    private BuildSandbox Plan(string plan, BuildRequest request, RestoreHome? home)
    {
        return plan is TheBuild
            ? BuildSandboxPlan.For(request, RunDirectory, Bubblewrap, home)
            : BuildSandboxPlan.ForRestore(request, Directory.CreateDirectory(RunDirectory).FullName, Bubblewrap, AnyRestoreNetwork.Programs, home);
    }

    private static List<SandboxRootPin> PinsNamed(BuildSandbox sandbox, string what) => [.. (sandbox.PinnedRoots ?? []).Where(pin => pin.What == what)];

    private BuildRequest Request(string netCoreRoot, bool selfPolicy)
    {
        return BuildRequestBuilder.Full(
            Repository,
            Path.Combine(netCoreRoot, "dotnet"),
            new TrustRoots(HomePackages, netCoreRoot, sdkVersion: null, Repository),
            tempRoot: Directory.CreateDirectory(Path.Combine(_root, "tmproot")).FullName,
            selfPolicy: selfPolicy);
    }

    private static void RequireOutsideTmp(string path)
    {
        Assert.SkipWhen(
            BuildSandboxArguments.TmpfsMounts.Any(mount => BuildSandboxPlan.PathEqualsOrUnder(path, mount)),
            $"{path} lies under a tmpfs the sandbox closes on this host, so no plan pins it");
    }

    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
}
