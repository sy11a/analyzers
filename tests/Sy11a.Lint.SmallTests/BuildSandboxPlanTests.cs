using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The sandbox plan (decision 0009): which roots the gated build sees read-only and which stay writable, for the build
/// (<c>For</c>) and for the restore (<c>ForRestore</c>). Pure path lists; the file system entries are the run directory, a
/// temp directory of the class's own, because the restore plan writes its resolv.conf there (#1438 part b), and the packages
/// root, another, because the restore plan creates an empty placeholder there for each gate id it lacks and binds it read-only
/// after every other read-only path (#1506; no $HOME here, so the restore binds that root writable). The restore lists end
/// with those placeholders; they fail on HEAD~1, which made none (and whose fixed packages root could not hold them).
/// </summary>
public sealed class BuildSandboxPlanTests : IDisposable
{
    private const string NetCore = "/usr/share/dotnet";
    private const string Repo = "/work/repo";
    private const string WorkDir = "/work/repo/src";

    // The token the theory rows spell a path under the run directory with; the row replaces it with the real directory.
    private const string RunToken = "{run}";

    // The token the theory rows spell a path under the packages root with.
    private const string PackagesToken = "{packages}";

    // Any path stamps the same: the plan carries the bwrap the sandbox decision resolved (#951), it never builds one.
    private const string Bubblewrap = "/usr/bin/bwrap";

    private static readonly string _toolDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    // The gate's ids in the gate's order (GateToolDirectoriesTests pins the production list against the tool projects).
    private static readonly string[] _gateIds = ["sy11a.lint", "sy11a.arch", "sy11a.test", "sy11a.docs", "sy11a.git", "sy11a.opsec"];

    // The run directory: a real, empty directory of the class's own, because the restore plan writes its resolv.conf there.
    private string RunDir { get; } = ResolvedPath.Of(Directory.CreateTempSubdirectory("sy11a-plan-run-").FullName);

    // The packages root: a real, empty directory of the class's own, because the restore plan creates its gate-id
    // placeholders there (#1506).
    private string Packages { get; } = ResolvedPath.Of(Directory.CreateTempSubdirectory("sy11a-plan-packages-").FullName);

    // The restore plan's last read-only paths: a placeholder for each gate id, all absent from the empty packages root, in
    // the gate's id order (#1506).
    private string[] Placeholders => [.. _gateIds.Select(id => Path.Combine(Packages, id))];

    public void Dispose()
    {
        Directory.Delete(RunDir, recursive: true);
        Directory.Delete(Packages, recursive: true);
    }

    // A theory row's path with the run directory and the packages root put in for their tokens.
    private string Spelled(string path) => path.Replace(RunToken, RunDir, StringComparison.Ordinal).Replace(PackagesToken, Packages, StringComparison.Ordinal);

    // #951: both plans stamp the resolved bwrap full path unchanged — the one path the probe, the restore and the build start.
    [Fact]
    public void ForAndForRestore_StampTheBubblewrapPathUnchanged()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null);

        Assert.Equal(Bubblewrap, BuildSandboxPlan.For(request, RunDir, Bubblewrap).BubblewrapPath, StringComparer.Ordinal);
        Assert.Equal(Bubblewrap, BuildSandboxPlan.ForRestore(request, RunDir, Bubblewrap, AnyRestoreNetwork.Programs).BubblewrapPath, StringComparer.Ordinal);
    }

    // #1437, #1438 part b: only the restore has a network (it fetches from NuGet), and it is one of its own - the given
    // setpriv, unshare and pasta, and the resolv.conf the plan wrote into the run directory, pasta's forwarder and nothing else; the
    // build runs --no-restore and keeps the default, no network at all, so the host's abstract unix sockets stay out of its reach.
    [Fact]
    public void OnlyForRestore_HasItsOwnNetwork_WithTheGivenProgramsAndTheRunDirectorysResolvConf()
    {
        (BuildSandbox build, BuildSandbox restore) = BuildBoth(Request(selfPolicy: false, policy: null));

        Assert.Null(build.OwnNetwork);
        RestoreNetworkPrograms programs = AnyRestoreNetwork.Programs;
        Assert.Equal(new RestoreNetwork(programs.SetprivPath, programs.UnsharePath, programs.PastaPath, Path.Combine(RunDir, "resolv.conf")), restore.OwnNetwork);
        Assert.Equal(RestoreNetwork.ResolvConfContent, File.ReadAllText(Path.Combine(RunDir, "resolv.conf")));
    }

    // #1438 part b: the run directory is writable to the sandboxes of the run, so a link planted at <run>/resolv.conf is
    // replaced by the plan's own file, never followed into the file it points to.
    [Fact]
    public void ForRestore_ALinkPlantedAtTheResolvConf_IsReplacedNotFollowed()
    {
        string victim = Path.Combine(RunDir, "victim.txt");
        File.WriteAllText(victim, "the user's file");
        string resolvConf = Path.Combine(RunDir, "resolv.conf");
        _ = File.CreateSymbolicLink(resolvConf, victim);

        _ = BuildSandboxPlan.ForRestore(Request(selfPolicy: false, policy: null), RunDir, Bubblewrap, AnyRestoreNetwork.Programs);

        Assert.Equal("the user's file", File.ReadAllText(victim));
        Assert.Null(new FileInfo(resolvConf).LinkTarget);
        Assert.Equal(RestoreNetwork.ResolvConfContent, File.ReadAllText(resolvConf));
    }

    // #1438 part b: a restore plan without network programs is refused outright - the restore never runs in the host's network.
    [Fact]
    public void ForRestore_WithoutNetworkPrograms_Throws()
        => _ = Assert.Throws<ArgumentNullException>(() => BuildSandboxPlan.ForRestore(Request(selfPolicy: false, policy: null), RunDir, Bubblewrap, network: null!));

    [Fact]
    public void For_ZeroOneRequest_BindsPackagesSdkAndToolReadOnlyInThatOrder()
    {
        BuildSandbox plan = BuildSandboxPlan.For(Request(selfPolicy: false, policy: null), RunDir, Bubblewrap);

        Assert.Equal([Packages, NetCore, _toolDirectory], plan.ReadOnlyPaths);
        Assert.Equal([Repo, WorkDir, RunDir], plan.WritablePaths);
    }

    [Fact]
    public void ForRestore_ZeroOneRequest_MovesThePackagesRootToTheFrontOfTheWritablePaths()
    {
        BuildSandbox plan = BuildSandboxPlan.ForRestore(Request(selfPolicy: false, policy: null), RunDir, Bubblewrap, AnyRestoreNetwork.Programs);

        Assert.Equal([NetCore, _toolDirectory, .. Placeholders], plan.ReadOnlyPaths);
        Assert.Equal([Packages, Repo, WorkDir, RunDir], plan.WritablePaths);
    }

    [Fact]
    public void ThePackagesRoot_IsReadOnlyInForAndWritableOnlyInForRestore()
    {
        (BuildSandbox build, BuildSandbox restore) = BuildBoth(Request(selfPolicy: false, policy: null));

        Assert.Contains(Packages, build.ReadOnlyPaths, StringComparer.Ordinal);
        AssertInNeither(Packages, build.WritablePaths, restore.ReadOnlyPaths);
        Assert.Equal(Packages, restore.WritablePaths[0]);
    }

    [Fact]
    public void SelfPolicy_LeavesTheToolDirectoryOutOfBothPlans()
    {
        BuildRequest request = Request(selfPolicy: true, policy: null);

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        Assert.Equal([Packages, NetCore], build.ReadOnlyPaths);
        Assert.Equal([NetCore, .. Placeholders], restore.ReadOnlyPaths);
    }

    [Fact]
    public void ProfileRequest_AddsPolicyCopiesDemotedDirectoriesHouseRulesAndInjectFilesAfterTheTool()
    {
        PolicyResolution policy = Policy(
            Resolved("/tmp/t/policy/meziantou.analyzer/2.0.0"),
            Resolved("/tmp/t/policy/sy11a.analyzers/1.0.0"));
        BuildRequest request = Request(selfPolicy: false, policy) with
        {
            InjectFile = "/tmp/t/inject/sy11a.inject.props",
            InjectGlobalConfigPath = "/tmp/t/inject/sy11a.inject.globalconfig",
            InjectDemotedMainConfigPath = "/tmp/t/inject/demoted/main.globalconfig",
            InjectDemotedTestProjectsConfigPath = "/tmp/t/inject/demoted-tests/tests.globalconfig",
            InjectBannedSymbolsCopyPath = "/tmp/t/house-rules/BannedSymbols.txt",
        };

        BuildSandbox plan = BuildSandboxPlan.For(request, RunDir, Bubblewrap);

        Assert.Equal(
            [
                Packages,
                NetCore,
                _toolDirectory,
                "/tmp/t/policy/meziantou.analyzer/2.0.0",
                "/tmp/t/policy/sy11a.analyzers/1.0.0",
                "/tmp/t/inject/demoted",
                "/tmp/t/inject/demoted-tests",
                "/tmp/t/house-rules",
                "/tmp/t/inject/sy11a.inject.props",
                "/tmp/t/inject/sy11a.inject.globalconfig",
                "/tmp/t/inject/profile",
            ],
            plan.ReadOnlyPaths);
        Assert.Equal([Repo, WorkDir, RunDir], plan.WritablePaths);
    }

    [Fact]
    public void ProfileRequest_ForRestoreKeepsThePolicyBindsAndOnlyDropsThePackagesRoot()
    {
        PolicyResolution policy = Policy(Resolved("/tmp/t/policy/meziantou.analyzer/2.0.0"));
        BuildRequest request = Request(selfPolicy: false, policy) with { InjectFile = "/tmp/t/inject/sy11a.inject.props" };

        BuildSandbox restore = BuildSandboxPlan.ForRestore(request, RunDir, Bubblewrap, AnyRestoreNetwork.Programs);

        Assert.Equal(
            [NetCore, _toolDirectory, "/tmp/t/policy/meziantou.analyzer/2.0.0", "/tmp/t/inject/sy11a.inject.props", "/tmp/t/inject/profile", .. Placeholders],
            restore.ReadOnlyPaths);
        Assert.Equal([Packages, Repo, WorkDir, RunDir], restore.WritablePaths);
    }

    [Fact]
    public void ProfileRequest_NullAndEmptyInjectPaths_AreSkipped()
    {
        PolicyResolution policy = Policy();
        BuildRequest request = Request(selfPolicy: false, policy) with
        {
            InjectFile = string.Empty,
            InjectGlobalConfigPath = null,
            InjectDemotedMainConfigPath = string.Empty,
            InjectDemotedTestProjectsConfigPath = null,
            InjectBannedSymbolsCopyPath = null,
        };

        BuildSandbox plan = BuildSandboxPlan.For(request, RunDir, Bubblewrap);

        Assert.Equal([Packages, NetCore, _toolDirectory], plan.ReadOnlyPaths);
    }

    // A failed trust leaves the roots empty; an empty path must never reach bwrap, so the plan drops it (the pipeline does
    // not sandbox in that case anyway).
    [Fact]
    public void EmptyTrustRoots_AreSkipped()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with { Trust = new TrustRoots(string.Empty, string.Empty, sdkVersion: null, Repo) };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        Assert.Equal([_toolDirectory], build.ReadOnlyPaths);
        Assert.Equal([_toolDirectory], restore.ReadOnlyPaths);
        Assert.Equal([Repo, WorkDir, RunDir], restore.WritablePaths);
    }

    // The directory of the lint targets (a per-run copy under the closed /tmp) is bound read-only in both plans when no known
    // root already shows it; it follows the tool directory and precedes the policy and extra paths.
    [Fact]
    public void TargetsDirectoryOutsideTheKnownRoots_IsBoundReadOnlyInBothPlans()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with { TargetsPath = "/tmp/sy11a-lint-x/tool/sy11a-lint.targets" };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        Assert.Equal([Packages, NetCore, _toolDirectory, "/tmp/sy11a-lint-x/tool"], build.ReadOnlyPaths);
        Assert.Equal([NetCore, _toolDirectory, "/tmp/sy11a-lint-x/tool", .. Placeholders], restore.ReadOnlyPaths);
        Assert.DoesNotContain("/tmp/sy11a-lint-x/tool", build.WritablePaths, StringComparer.Ordinal);
        Assert.DoesNotContain("/tmp/sy11a-lint-x/tool", restore.WritablePaths, StringComparer.Ordinal);
    }

    // --self-policy: the targets live in the repository's own bin folder, a writable root; a read-only bind inside it would break
    // that project's build.
    [Theory]
    [InlineData("/work/repo/src/Sy11a.Lint/bin/Debug/sy11a-lint.targets")]
    [InlineData("/work/repo/src/x/sy11a-lint.targets")]
    [InlineData(RunToken + "/tool/sy11a-lint.targets")]
    [InlineData(PackagesToken + "/sy11a.analyzers/1.0.0/sy11a-lint.targets")]
    public void TargetsDirectoryUnderAKnownRoot_IsNotBoundInEitherPlan(string targetsPath)
    {
        BuildRequest request = Request(selfPolicy: true, policy: null) with { TargetsPath = Spelled(targetsPath) };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        Assert.Equal([Packages, NetCore], build.ReadOnlyPaths);
        Assert.Equal([NetCore, .. Placeholders], restore.ReadOnlyPaths);
    }

    // The target of an affected run is a generated selection file next to the run (for example <tempRoot>/slnf/sel.slnx), under
    // the closed /tmp; its directory must stay visible, read-only.
    [Fact]
    public void TargetDirectoryOutsideTheKnownRoots_IsBoundReadOnlyInBothPlans()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with { Target = "/tmp/run-x/slnf/sel.slnx" };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        foreach (BuildSandbox plan in new[] { build, restore })
        {
            // Exactly the directory of the file: never an ancestor, and never the whole /tmp mount.
            Assert.Contains("/tmp/run-x/slnf", plan.ReadOnlyPaths, StringComparer.Ordinal);
            Assert.DoesNotContain("/tmp", plan.ReadOnlyPaths, StringComparer.Ordinal);
            Assert.DoesNotContain("/tmp/run-x", plan.ReadOnlyPaths, StringComparer.Ordinal);
            Assert.DoesNotContain("/tmp/run-x/slnf", plan.WritablePaths, StringComparer.Ordinal);
        }
    }

    // A target (or targets file) directly in /tmp would make its directory the tmpfs mount itself: binding it back would undo the
    // closed /tmp, so the plan refuses ("whole tmpfs mount", task 22).
    [Fact]
    public void TargetDirectlyInTheTmpMount_IsRefused()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with { Target = "/tmp/sel.slnx" };

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.For(request, RunDir, Bubblewrap));

        Assert.Contains("whole tmpfs mount", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/work/repo/App.slnx")]
    [InlineData("/work/repo/src/App/App.csproj")]
    [InlineData(RunToken + "/sel.slnx")]
    public void TargetDirectoryUnderAKnownRoot_IsNotBoundInEitherPlan(string target)
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with { Target = Spelled(target) };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        AssertDefaultReadOnlyPaths(build, restore);
    }

    // Extra binds (the NuGet chain and the walked-up build files, decision 0009) already visible through a writable root or
    // the packages root are skipped in both plans; the others follow the existing read-only paths, in the given order.
    [Fact]
    public void ExtraBinds_UnderOrEqualToAKnownRoot_AreSkippedInBothPlans()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with
        {
            SandboxReadOnlyBinds =
            [
                Repo,
                Repo + "/NuGet.config",
                WorkDir + "/feed",
                RunDir + "/nuget/NuGet.config",
                RunDir,
                Packages,
                Packages + "/sy11a.analyzers",
            ],
        };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        AssertDefaultReadOnlyPaths(build, restore);
    }

    [Fact]
    public void ExtraBinds_OutsideTheKnownRoots_AreAppendedAfterTheExistingReadOnlyPathsInBothPlans()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with
        {
            SandboxReadOnlyBinds = ["/tmp/feed", Repo + "/NuGet.config", "/tmp/Directory.Build.props", "/tmp/nuget/NuGet.config"],
        };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        Assert.Equal([Packages, NetCore, _toolDirectory, "/tmp/feed", "/tmp/Directory.Build.props", "/tmp/nuget/NuGet.config"], build.ReadOnlyPaths);
        Assert.Equal([NetCore, _toolDirectory, "/tmp/feed", "/tmp/Directory.Build.props", "/tmp/nuget/NuGet.config", .. Placeholders], restore.ReadOnlyPaths);
        Assert.Equal([Repo, WorkDir, RunDir], build.WritablePaths);
    }

    // "Under" is a path-segment test: a sibling whose name merely starts with a root's name is not under it.
    [Fact]
    public void ExtraBind_WhoseNameOnlyStartsLikeARoot_IsKept()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with
        {
            SandboxReadOnlyBinds = [Repo + "-feed", Packages + "-extra", RunDir + "2/x"],
        };

        BuildSandbox build = BuildSandboxPlan.For(request, RunDir, Bubblewrap);

        Assert.Equal([Packages, NetCore, _toolDirectory, Repo + "-feed", Packages + "-extra", RunDir + "2/x"], build.ReadOnlyPaths);
    }

    [Fact]
    public void ExtraBinds_AfterTheProfilePolicyPaths()
    {
        PolicyResolution policy = Policy(Resolved("/tmp/t/policy/meziantou.analyzer/2.0.0"));
        BuildRequest request = Request(selfPolicy: false, policy) with { SandboxReadOnlyBinds = ["/tmp/feed"] };

        BuildSandbox build = BuildSandboxPlan.For(request, RunDir, Bubblewrap);

        Assert.Equal([Packages, NetCore, _toolDirectory, "/tmp/t/policy/meziantou.analyzer/2.0.0", "/tmp/feed"], build.ReadOnlyPaths);
    }

    // #499: the affected selection now lives in the repository (a writable root), so the run directory holding it is bound
    // read-only on top of the writable repository root, in both plans: the restore runs repository code.
    [Fact]
    public void SelectionHash_BindsTheRunDirectoryReadOnlyEvenUnderTheWritableRepository()
    {
        const string runDirectory = Repo + "/artifacts/sy11a-lint/0123456789abcdef0123456789abcdef";
        BuildRequest request = Request(selfPolicy: false, policy: null) with { Target = runDirectory + "/selection.slnf", SelectionHash = "abc" };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        Assert.Equal([Packages, NetCore, _toolDirectory, runDirectory], build.ReadOnlyPaths);
        Assert.Equal([NetCore, _toolDirectory, runDirectory, .. Placeholders], restore.ReadOnlyPaths);
        AssertWritableInBothAndNotUnder(build, restore, Repo, runDirectory);
    }

    [Fact]
    public void SelectionHash_BindsExactlyTheRunDirectory_NotTheRepositoryOrTheLintDirectory()
    {
        const string lintDirectory = Repo + "/artifacts/sy11a-lint";
        const string runDirectory = lintDirectory + "/0123456789abcdef0123456789abcdef";
        BuildRequest request = Request(selfPolicy: false, policy: null) with { Target = runDirectory + "/selection.slnx", SelectionHash = "abc" };

        BuildSandbox build = BuildSandboxPlan.For(request, RunDir, Bubblewrap);

        Assert.Contains(runDirectory, build.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.DoesNotContain(lintDirectory, build.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.DoesNotContain(Repo, build.ReadOnlyPaths, StringComparer.Ordinal);
    }

    [Fact]
    public void WithoutSelectionHash_ATargetUnderTheRepository_StaysUnboundAsBefore()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with
        {
            Target = Repo + "/artifacts/sy11a-lint/0123456789abcdef0123456789abcdef/selection.slnf",
            SelectionHash = null,
        };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        AssertDefaultReadOnlyPaths(build, restore);
    }

    [Fact]
    public void SelectionHash_KeepsTheRunDirectoryBeforeThePolicyAndExtraBinds()
    {
        const string runDirectory = Repo + "/artifacts/sy11a-lint/0123456789abcdef0123456789abcdef";
        PolicyResolution policy = Policy(Resolved("/tmp/t/policy/meziantou.analyzer/2.0.0"));
        BuildRequest request = Request(selfPolicy: false, policy) with
        {
            Target = runDirectory + "/selection.slnf",
            SelectionHash = "abc",
            SandboxReadOnlyBinds = ["/tmp/feed"],
        };

        BuildSandbox build = BuildSandboxPlan.For(request, RunDir, Bubblewrap);

        Assert.Equal([Packages, NetCore, _toolDirectory, runDirectory, "/tmp/t/policy/meziantou.analyzer/2.0.0", "/tmp/feed"], build.ReadOnlyPaths);
    }

    // #1043: AppContext.BaseDirectory carries a trailing separator; the plan lists the tool directory in ONE spelling
    // (trimmed), so the working-directory guard recognises a working directory at or inside it, however it is spelled.
    [Theory]
    [InlineData("")]
    [InlineData("sub")]
    public void WorkingDirectoryAtOrInsideTheToolDirectory_IsRefusedByBothPlans(string below)
    {
        string toolDirectory = _toolDirectory;
        Assert.EndsWith("/", AppContext.BaseDirectory, StringComparison.Ordinal);
        string workingDirectory = below is { Length: 0 } ? AppContext.BaseDirectory : AppContext.BaseDirectory + below;
        BuildRequest request = Request(selfPolicy: false, policy: null) with { BuildWorkingDirectory = workingDirectory };

        (BuildSandboxException build, BuildSandboxException restore) = RefuseBoth(request);

        AssertRefusal(build, workingDirectory, toolDirectory, "the build sandbox");
        AssertRefusal(restore, workingDirectory, toolDirectory, "the restore sandbox");
    }

    // #1043 (Opus M1): the file system root contains every path; trailing and doubled separators change nothing.
    [Theory]
    [InlineData("/home/u", "/", true)]
    [InlineData("/home/u", "//", true)]
    [InlineData("/", "/", true)]
    [InlineData("/home/u/", "/home/u", true)]
    [InlineData("/home/user", "/home/u", false)]
    public void PathEqualsOrUnder_TreatsTheFileSystemRootAsContainingEverything(string path, string root, bool expected) =>
        Assert.Equal(expected, BuildSandboxPlan.PathEqualsOrUnder(path, root));

    // #1070's nit: the trust roots' IsAtOrUnder is '/'-based (its callers pass PathHelper.ResolveFinal output, which is
    // '/'-spelled on every platform): equality counts, a string prefix does not, an empty root contains nothing, and the
    // Windows-style drive paths behave the same when called directly on Linux (the Opus final of PR #1212, MAJOR 1).
    [Theory]
    [InlineData("/home/a", "/home/a", true)]
    [InlineData("/home/a/x", "/home/a", true)]
    [InlineData("/home/a/", "/home/a", true)]
    [InlineData("/home/ab", "/home/a", false)]
    [InlineData("/home/a", "/home/ab", false)]
    [InlineData("/home/a", "", false)]
    [InlineData("C:/r/x", "C:/r", true)]
    [InlineData("C:/r", "C:/r", true)]
    [InlineData("C:/r/x", "C:/r/", true)]
    [InlineData("C:/rx", "C:/r", false)]
    [InlineData("C:/r", "C:/rx", false)]
    public void TrustRootsIsAtOrUnder_IsSlashBasedAndSegmentWhole(string path, string root, bool expected) =>
        Assert.Equal(expected, TrustRoots.IsAtOrUnder(path, root));

    [Fact]
    public void ThePlansListTheToolDirectoryWithoutATrailingSeparator()
    {
        BuildRequest request = Request(selfPolicy: false, policy: null);

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        string toolDirectory = _toolDirectory;
        Assert.Contains(toolDirectory, build.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.Contains(toolDirectory, restore.ReadOnlyPaths, StringComparer.Ordinal);
    }

    // #1070's delta MAJOR: the build working directory (the process cwd) is bound writable by BOTH plans. At or inside a
    // trusted root while outside the repository, that writable bind would sit inside a subtree the plan protects read-only
    // (and the argument builder's covering skip would drop the read-only bind under $HOME), so the PLAN refuses it - the
    // BuildSandboxException the stage maps to SY-SANDBOX, exit 2. The home is null here: the build keeps the packages root
    // read-only on every shape, the SDK root rides the read-only list in both plans.
    [Theory]
    [InlineData(NetCore, NetCore)]
    [InlineData(NetCore + "/sdk/10.0.106", NetCore)]
    [InlineData(NetCore + "/sdk/10.0.106/Sdks/Microsoft.NET.Sdk", NetCore)]
    public void WorkingDirectoryAtOrInsideTheSdkRoot_IsRefusedByBothPlans(string workingDirectory, string readOnlyRoot)
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with { BuildWorkingDirectory = workingDirectory };

        (BuildSandboxException build, BuildSandboxException restore) = RefuseBoth(request);

        AssertRefusal(build, workingDirectory, readOnlyRoot, "the build sandbox");
        AssertRefusal(restore, workingDirectory, readOnlyRoot, "the restore sandbox");
    }

    [Theory]
    [InlineData(PackagesToken)]
    [InlineData(PackagesToken + "/sy11a.analyzers")]
    [InlineData(PackagesToken + "/sy11a.analyzers/1.0.0/analyzers/dotnet/cs")]
    public void WorkingDirectoryAtOrInsideThePackagesRoot_IsRefusedByTheBuildPlan(string workingDirectoryRow)
    {
        string workingDirectory = Spelled(workingDirectoryRow);
        BuildRequest request = Request(selfPolicy: false, policy: null) with { BuildWorkingDirectory = workingDirectory };

        BuildSandboxException build = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.For(request, RunDir, Bubblewrap));

        AssertRefusal(build, workingDirectory, Packages, "the build sandbox");
    }

    // The same refusal when the trusted folder is not the SDK or packages root but another read-only root of the plan
    // (the tool directory, a policy copy, a NuGet chain entry): the list walk names it.
    [Theory]
    [InlineData("/etc/nuget-chain")]
    [InlineData("/etc/nuget-chain/feed/inner")]
    public void WorkingDirectoryAtOrInsideAReadOnlyListEntry_IsRefusedByBothPlans(string workingDirectory)
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with
        {
            SandboxReadOnlyBinds = ["/etc/nuget-chain"],
            BuildWorkingDirectory = workingDirectory,
        };

        (BuildSandboxException build, BuildSandboxException restore) = RefuseBoth(request);

        AssertRefusal(build, workingDirectory, "/etc/nuget-chain", "the build sandbox");
        AssertRefusal(restore, workingDirectory, "/etc/nuget-chain", "the restore sandbox");
    }

    // Control for the equality distinction: a read-only bind STRICTLY UNDER the working directory is already writable through
    // the working directory's own bind, so the plan makes no read-only claim there and refuses nothing.
    [Theory]
    [InlineData("/work/elsewhere", "/work/elsewhere/ro-feed")]
    [InlineData("/", "/opt/x")]
    public void ReadOnlyBindStrictlyUnderTheWorkingDirectory_IsSkippedAndNotRefusedByBothPlans(string workingDirectory, string bind)
    {
        BuildRequest request = Request(selfPolicy: false, policy: null) with
        {
            SandboxReadOnlyBinds = [bind],
            BuildWorkingDirectory = workingDirectory,
        };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        AssertBindSkippedAndDirectoryWritable(build, restore, bind, workingDirectory);
    }

    // Controls: the repository exemption (a cwd at or under the repository covers nothing the plan could refuse) and a
    // cwd outside every trusted root - including the segment-boundary neighbours of the roots, which merely share a prefix.
    [Theory]
    [InlineData(Repo)]
    [InlineData(Repo + "/src")]
    [InlineData(Repo + "/src/deep/er")]
    [InlineData("/work/elsewhere")]
    [InlineData(NetCore + "-other")]
    [InlineData(PackagesToken + "-other/x")]
    public void WorkingDirectoryInTheRepositoryOrOutsideEveryTrustedRoot_IsAllowedInBothPlans(string workingDirectoryRow)
    {
        string workingDirectory = Spelled(workingDirectoryRow);
        BuildRequest request = Request(selfPolicy: false, policy: null) with { BuildWorkingDirectory = workingDirectory };

        (BuildSandbox build, BuildSandbox restore) = BuildBoth(request);

        Assert.Contains(workingDirectory, build.WritablePaths, StringComparer.Ordinal);
        Assert.Contains(workingDirectory, restore.WritablePaths, StringComparer.Ordinal);
    }

    // The two plans of one request, built the way every both-plans test arranges them.
    private (BuildSandbox Build, BuildSandbox Restore) BuildBoth(BuildRequest request)
        => (BuildSandboxPlan.For(request, RunDir, Bubblewrap), BuildSandboxPlan.ForRestore(request, RunDir, Bubblewrap, AnyRestoreNetwork.Programs));

    // The refusals of the two plans of one request, each asserted to throw.
    private (BuildSandboxException Build, BuildSandboxException Restore) RefuseBoth(BuildRequest request)
    {
        BuildSandboxException build = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.For(request, RunDir, Bubblewrap));
        BuildSandboxException restore = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.ForRestore(request, RunDir, Bubblewrap, AnyRestoreNetwork.Programs));
        return (build, restore);
    }

    // The build plan's default read-only paths and the restore plan's (the packages root is writable there).
    private void AssertDefaultReadOnlyPaths(BuildSandbox build, BuildSandbox restore)
    {
        Assert.Equal([Packages, NetCore, _toolDirectory], build.ReadOnlyPaths);
        Assert.Equal([NetCore, _toolDirectory, .. Placeholders], restore.ReadOnlyPaths);
    }

    // The bind is left out of both read-only lists, and the working directory is writable in both plans.
    private static void AssertBindSkippedAndDirectoryWritable(BuildSandbox build, BuildSandbox restore, string bind, string workingDirectory)
    {
        AssertInNeither(bind, build.ReadOnlyPaths, restore.ReadOnlyPaths);
        AssertInBoth(workingDirectory, build.WritablePaths, restore.WritablePaths);
    }

    // The first path is writable in both plans, the second in neither.
    private static void AssertWritableInBothAndNotUnder(BuildSandbox build, BuildSandbox restore, string writable, string readOnly)
    {
        AssertInBoth(writable, build.WritablePaths, restore.WritablePaths);
        AssertInNeither(readOnly, build.WritablePaths, restore.WritablePaths);
    }

    private static void AssertInBoth(string path, IReadOnlyList<string> first, IReadOnlyList<string> second)
        => AssertPresence(path, present: true, first, second);

    private static void AssertInNeither(string path, IReadOnlyList<string> first, IReadOnlyList<string> second)
        => AssertPresence(path, present: false, first, second);

    private static void AssertPresence(string path, bool present, params IReadOnlyList<string>[] lists)
    {
        foreach (IReadOnlyList<string> list in lists)
        {
            Assert.Equal(present, list.Contains(path, StringComparer.Ordinal));
        }
    }

    // Pins what a refusal names: the working directory (the covered writable root), the read-only path it lies at or inside,
    // the sandbox that throws it (M-1's shape) and the fix hint. The hint is the same sentence for every refusal.
    private static void AssertRefusal(BuildSandboxException exception, string workingDirectory, string readOnlyPath, string sandboxSubject)
    {
        Assert.Contains("sandbox writable root " + workingDirectory + " (the build working directory)", exception.Message, StringComparison.Ordinal);
        Assert.Contains("lies at or inside " + readOnlyPath + " (", exception.Message, StringComparison.Ordinal);
        Assert.Contains("outside the repository " + Repo, exception.Message, StringComparison.Ordinal);
        Assert.Contains(sandboxSubject + " cannot keep " + readOnlyPath + " protected", exception.Message, StringComparison.Ordinal);
        Assert.Contains("run the gate from inside the repository or from any working directory outside " + readOnlyPath, exception.Message, StringComparison.Ordinal);
    }

    private static PolicyResolution Policy(params ResolvedPackage[] packages) => new(packages, []);

    private static ResolvedPackage Resolved(string directory)
        => new(new PolicyPackage("p", "1.0.0"), directory, [], []);

    private BuildRequest Request(bool selfPolicy, PolicyResolution? policy)
    {
        return BuildRequestBuilder.Full(
            Repo,
            NetCore + "/dotnet",
            new TrustRoots(Packages, NetCore, sdkVersion: null, Repo),
            target: Repo + "/App.slnx",
            tempRoot: "/tmp/t",
            targetsPath: Repo + "/bin/sy11a-lint.targets",
            workingDirectory: WorkDir,
            selfPolicy: selfPolicy,
            policy: policy);
    }
}
