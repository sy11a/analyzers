using System.Diagnostics;
using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The restore sandbox's plan around the read-only $HOME (decision 0009 as amended 2026-10-28, #962): the real $HOME is bound
/// read-only in the restore sandbox, always, the packages root under it is never made writable, and the throwaway binds of the
/// non-warm paths nest inside that read-only $HOME - writable at their own path, read-only everywhere else under it. The tests
/// point the process HOME at a fixture home they build, so the plan runs against a known state; the environment is
/// process-wide, so the class runs alone.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
public sealed partial class RestoreHomeSandboxPlanTests : IDisposable
{
    // Any path pins the plan lists: the bwrap the sandbox carries is stamped unchanged, never built by the plan (#951).
    private const string AnyBubblewrap = "/usr/bin/bwrap";

    // The two of the amendment's three $HOME paths the rows below name, relative to $HOME.
    private const string Dotnet = ".dotnet";

    private const string Nuget = ".nuget";

    private readonly string _root;

    private readonly string _home;

    private readonly string _runDirectory;

    private readonly string _repository;

    private readonly string _workDirectory;

    public RestoreHomeSandboxPlanTests()
    {
        _root = Directory.CreateTempSubdirectory("sy11a-restoreplan-").FullName;
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        _runDirectory = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        _repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        _workDirectory = Directory.CreateDirectory(Path.Combine(_repository, "work")).FullName;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void TheRestorePlan_BindsTheRealHomeReadOnlyFirst()
    {
        RestoreHome home = Prepare();

        BuildSandbox restore = PlanRestore(Request(), home);

        Assert.Equal(_home, restore.ReadOnlyPaths[0]);
        Assert.DoesNotContain(_home, restore.WritablePaths, StringComparer.Ordinal);
    }

    // Since #1023 the build plan binds the real $HOME read-only too - the restore amendment's own early
    // slot, mounted before every writable bind - and carries the run's home REDUCED to that one bind: no
    // writable throwaway stage, no warm http-cache cover, no configured writable home roots. The
    // restore-only stages of the built argument list stay empty; the M-3 echo, when the run has one,
    // rides ReadOnlyThrowawayBinds (kept on the reduced carrier in the rows below).
    [Fact]
    public void TheBuildPlan_BindsTheRealHomeReadOnlyFirstAndCarriesItReduced()
    {
        string feed = Path.Combine(_home, "ci", "feed-packages");
        _ = Directory.CreateDirectory(feed);
        RestoreHome home = Prepare(feed);
        Assert.NotEmpty(home.ThrowawayBinds);
        Assert.Equal([feed], home.WritableHomeRoots);

        BuildSandbox build = PlanBuild(Request(feed), home);

        Assert.Equal(_home, build.ReadOnlyPaths[0]);
        Assert.NotNull(build.RestoreHome);
        RestoreHome reduced = build.RestoreHome!;
        Assert.Equal(_home, reduced.Home);
        Assert.Empty(reduced.ThrowawayBinds);
        Assert.Empty(reduced.WritableHomeRoots!);
        Assert.Null(reduced.HttpCacheThrowaway);
        Assert.Null(reduced.HttpCacheOverlay);
        Assert.DoesNotContain(feed, build.WritablePaths, StringComparer.Ordinal);
        IReadOnlyList<string> arguments = BuildArguments(build);
        List<string> list = [.. arguments];
        int homeBind = IndexOfReadOnlyBind(list, _home, "the $HOME is not bound read-only.");
        Assert.Equal(_home, list[homeBind + 1], StringComparer.Ordinal);
        Assert.True(homeBind < list.IndexOf("--bind"), "the read-only $HOME must come before every writable bind.");
        Assert.DoesNotContain("--overlay-src", list, StringComparer.Ordinal);
        Assert.DoesNotContain(arguments, path => path.Contains("restore-home", StringComparison.Ordinal));
    }

    // The default packages root, ~/.nuget/packages, lies under the read-only $HOME: it is never made writable, warm or not.
    [Fact]
    public void APackagesRootUnderTheHome_IsNeverWritableInTheRestore()
    {
        string packages = Directory.CreateDirectory(Path.Combine(_home, ".nuget", "packages")).FullName;
        RestoreHome home = Prepare();

        BuildSandbox restore = PlanRestore(Request(packages), home);

        Assert.DoesNotContain(packages, restore.WritablePaths, StringComparer.Ordinal);
        Assert.DoesNotContain(packages, restore.ReadOnlyPaths, StringComparer.Ordinal);
    }

    // A packages root OUTSIDE the read-only $HOME stays writable in the restore, as the 2026-10-18 amendment decided: the
    // restore is the step that writes it.
    [Fact]
    public void APackagesRootOutsideTheHome_StaysWritableInTheRestore()
    {
        string packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        RestoreHome home = Prepare();

        BuildSandbox restore = PlanRestore(Request(packages), home);

        Assert.Equal(packages, restore.WritablePaths[0]);
    }

    // The throwaway of the $HOME/.nuget path covers the packages root under it, so a partial host's restore still writes its
    // packages into the throwaway and not into the real tree.
    [Fact]
    public void TheNuGetThrowaway_CoversThePackagesRootUnderTheHome()
    {
        string packages = Directory.CreateDirectory(Path.Combine(_home, ".nuget", "packages")).FullName;
        RestoreHome home = Prepare();

        ThrowawayBind[] nuget = [.. home.ThrowawayBinds.Where(b => b.Destination.EndsWith(".nuget", StringComparison.Ordinal))];
        ThrowawayBind bind = Assert.Single(nuget);

        Assert.StartsWith(bind.Destination + Path.DirectorySeparatorChar, packages, StringComparison.Ordinal);
    }

    // The mount order (decision 0009 as amended, #962): the read-only $HOME comes before the writable binds, and the throwaway
    // binds between the writable and the read-only stage.
    [Fact]
    public void TheRestoreArgumentList_BindsTheHomeBeforeTheWritableBindsAndTheThrowawaysAfterThem()
    {
        RestoreHome home = Prepare();
        BuildSandbox restore = PlanRestore(Request(), home);

        IReadOnlyList<string> arguments = BuildArguments(restore);

        List<string> list = [.. arguments];
        int homeBind = list.IndexOf(_home);
        int firstBind = list.IndexOf("--bind");
        int throwawayBind = list.IndexOf(home.ThrowawayBinds[0].Source);
        Assert.True(homeBind > 0 && list[homeBind - 1] is "--ro-bind", "the $HOME is not bound read-only.");
        Assert.True(homeBind < firstBind, "the read-only $HOME must come before the writable binds.");
        Assert.True(firstBind < throwawayBind, "the throwaway binds must come after the writable binds.");
    }

    // The read-only $HOME is bound ONCE: a second bind of it, later in the list, would cover the throwaway binds mounted
    // inside it and turn them read-only (a later bind at a shallower path covers every earlier mount below it).
    [Fact]
    public void TheRestoreArgumentList_BindsTheReadOnlyHomeOnlyOnce()
    {
        RestoreHome home = Prepare();
        BuildSandbox restore = PlanRestore(Request(), home);

        IReadOnlyList<string> arguments = BuildArguments(restore);

        Assert.Equal(1, HomeBindCount([.. arguments]));
    }

    // #1437, #1438 part b over the real argument lists: the build plan carries --unshare-net, right after --unshare-ipc, so the
    // sandboxed build cannot reach the host's abstract unix sockets; the restore plan (it fetches from NuGet) has a network of
    // its own, so its list has no --unshare-net but the user namespace that maps the host user back inside pasta's, keeps the
    // rest of the closed side channels, and binds the run directory's resolv.conf over /etc/resolv.conf.
    [Fact]
    public void TheBuildArgumentList_UnsharesTheNetwork_AndTheRestoreArgumentListRunsInItsOwn()
    {
        RestoreHome home = Prepare();
        BuildSandbox build = PlanBuild(Request(), home);
        BuildSandbox restore = PlanRestore(Request(), home);

        List<string> buildList = BuildArguments(build);
        List<string> restoreList = BuildArguments(restore);

        Assert.Null(build.OwnNetwork);
        Assert.Equal(buildList.IndexOf("--unshare-ipc") + 1, buildList.IndexOf("--unshare-net"));
        Assert.NotNull(restore.OwnNetwork);
        Assert.DoesNotContain("--unshare-net", restoreList, StringComparer.Ordinal);
        Assert.Equal(["--unshare-pid", "--unshare-ipc", "--unshare-user", "--uid"], restoreList.GetRange(0, 4));
        Assert.Equal(["--cap-drop", "ALL", "--new-session", "--die-with-parent"], restoreList.GetRange(7, 4));
        // #1465: the destination is /etc/resolv.conf, or the first hop of its link chain under the closed /run where the host
        // links it there (Gate.Tests pins which, through BuildSandboxArguments.ResolvConfDestination); /run is remounted
        // read-only right after it when the host has /run.
        int source = restoreList.IndexOf(Path.Combine(_runDirectory, "resolv.conf"));
        Assert.True(source > 0, "the restore's resolv.conf is not bound.");
        Assert.Equal("--ro-bind", restoreList[source - 1]);
        string destination = restoreList[source + 1];
        Assert.True(
            destination is "/etc/resolv.conf" || destination.StartsWith("/run/", StringComparison.Ordinal),
            "the resolv.conf mounts neither over /etc/resolv.conf nor under /run: " + destination);
        Assert.Equal(Directory.Exists("/run") ? "--remount-ro" : "--setenv", restoreList[source + 2]);
    }

    // The number of read-only binds of the $HOME in the built argument list.
    private int HomeBindCount(List<string> list)
        => IndexesOfBind(list, "--ro-bind", _home, _home).Count;

    // The law itself, proved by the sandbox: the throwaway path is writable inside the restore sandbox, and the rest of the
    // read-only $HOME is not. The control write is the one the row expects to be refused, so it is allowed to fail: the
    // refusal is what the row pins, and the shell must not turn that expected refusal into the sandbox's exit code.
    [Fact]
    public async Task TheThrowawayPathIsWritableAndTheRestOfTheHomeIsNotAsync()
    {
        RequireLinux();
        string bubblewrap = await RequireUsableBubblewrapAsync();

        RestoreHome home = Prepare();
        ThrowawayBind bind = home.ThrowawayBinds[0];
        string control = Directory.CreateDirectory(Path.Combine(_home, "control")).FullName;
        BuildSandbox restore = BuildSandboxPlan.ForRestore(Request(), _runDirectory, bubblewrap, AnyRestoreNetwork.Programs, home);
        string command = $"echo probe > '{bind.Destination}/probe'; echo control > '{control}/probe' || true";

        string output = await RunShellAsync(bubblewrap, restore, command);

        Assert.True(
            File.Exists(Path.Combine(bind.Source, "probe")),
            "the throwaway path is not writable inside the sandbox." + Environment.NewLine + output);
        Assert.False(File.Exists(Path.Combine(control, "probe")), "the read-only $HOME was writable inside the sandbox.");
        Assert.Contains("Read-only file system", output, StringComparison.Ordinal);
    }

    // The MAJOR, live (#962, the Opus final round): inside the real BUILD sandbox the throwaway's SOURCE spelling -
    // the path the policy analyzer DLLs could be swapped through - is read-only, and the $HOME/.nuget spelling the
    // echo mounts stays read-only as before. The throwaway root sits under the run directory, which the build plan
    // binds writable, so without the identity bind the source spelling would be writable there; the listing proves
    // the spelling is REACHABLE inside the sandbox, so the refusal is the bind's and not a hidden path's.
    [Fact]
    public async Task TheThrowawaySourcePathIsReadOnlyInTheBuildSandboxAsync()
    {
        RequireLinux();
        string bubblewrap = await RequireUsableBubblewrapAsync();

        // A cold .nuget with a user NuGet.Config in it: the path is not warm (the packages folder is missing), so the
        // throwaway covers the run's packages root and the seed puts the config in it - the listing below can see it.
        string packages = Path.Combine(_home, Nuget, "packages");
        _ = Directory.CreateDirectory(Path.Combine(_home, Nuget, "NuGet"));
        await File.WriteAllTextAsync(Path.Combine(_home, Nuget, "NuGet", "NuGet.Config"), "<configuration />", TestContext.Current.CancellationToken);
        RestoreHome home = Prepare(packagesRoot: packages);
        ThrowawayBind bind = home.PackagesThrowaway!;
        BuildSandbox build = BuildSandboxPlan.For(Request(packagesRoot: packages), _runDirectory, bubblewrap, home);
        _ = await RunShellAsync(bubblewrap, build, ProbeCommand(bind));
        Assert.Contains("Read-only file system", ReadProbe("source.err"), StringComparison.Ordinal);
        Assert.Contains("Read-only file system", ReadProbe("echo.err"), StringComparison.Ordinal);
        Assert.Contains("NuGet", ReadProbe("listing.txt"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(bind.Source, "probe")), "the throwaway's source spelling was writable inside the sandbox.");
        Assert.False(File.Exists(Path.Combine(bind.Destination, "probe")), "the $HOME spelling was writable inside the sandbox.");
    }

    // The probe inside the sandbox: a write at the throwaway's source spelling, a write at the $HOME spelling the
    // echo mounts, and a listing of the source spelling. Each write's refusal goes into its own file, so the two
    // are told apart; the braces put the error redirect in place before the failing write, so the refusal lands in
    // the file instead of the sandbox's stderr.
    private string ProbeCommand(ThrowawayBind bind)
    {
        return $"{{ echo probe > '{bind.Source}/probe'; }} 2> '{_workDirectory}/source.err'; "
            + $"{{ echo probe > '{bind.Destination}/probe'; }} 2> '{_workDirectory}/echo.err'; "
            + $"ls '{bind.Source}' > '{_workDirectory}/listing.txt' 2>&1";
    }

    // One file the sandboxed command wrote into the writable working directory.
    private string ReadProbe(string name)
    {
        string path = Path.Combine(_workDirectory, name);
        Assert.True(File.Exists(path), "the sandboxed command wrote no " + name + ".");
        return File.ReadAllText(path);
    }

    // Test minor 1 (#962 delta): the identity read-only bind covers the WHOLE throwaway tree, not only the .nuget source -
    // the .dotnet and .local/share/NuGet sources are the restore's output too, and a link the restore planted in the .nuget
    // tree whose target is one of those spellings would reopen the same swap. The probe writes at both sibling sources and
    // expects the read-only refusal; the listing of each proves the spelling is REACHABLE inside the sandbox, so the
    // refusal is the bind's and not a hidden path's.
    [Fact]
    public async Task TheSiblingThrowawaySourcesAreReadOnlyInTheBuildSandboxAsync()
    {
        RequireLinux();
        string bubblewrap = await RequireUsableBubblewrapAsync();

        // The covering case: the .nuget throwaway covers the run's packages root, so the build plan binds the throwaway root
        // read-only as an identity bind.
        string packages = Path.Combine(_home, Nuget, "packages");
        _ = Directory.CreateDirectory(Path.Combine(_home, Nuget, "NuGet"));
        await File.WriteAllTextAsync(Path.Combine(_home, Nuget, "NuGet", "NuGet.Config"), "<configuration />", TestContext.Current.CancellationToken);
        RestoreHome home = Prepare(packagesRoot: packages);
        ThrowawayBind[] siblings = [.. home.ThrowawayBinds.Where(bind => bind != home.PackagesThrowaway)];
        Assert.Equal(2, siblings.Length);
        foreach (ThrowawayBind sibling in siblings)
        {
            await File.WriteAllTextAsync(Path.Combine(sibling.Source, "marker.txt"), "marker", TestContext.Current.CancellationToken);
        }

        BuildSandbox build = BuildSandboxPlan.For(Request(packagesRoot: packages), _runDirectory, bubblewrap, home);
        _ = await RunShellAsync(bubblewrap, build, SiblingProbeCommand(siblings));
        for (int index = 0; index < siblings.Length; index++)
        {
            string suffix = index.ToString(CultureInfo.InvariantCulture);
            Assert.Contains("Read-only file system", ReadProbe("sibling" + suffix + ".err"), StringComparison.Ordinal);
            Assert.Contains("marker.txt", ReadProbe("sibling" + suffix + ".listing"), StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(siblings[index].Source, "probe")), "a sibling throwaway source was writable inside the sandbox.");
        }
    }

    // The probe inside the sandbox: a write at each sibling throwaway source, its refusal in its own file, and a listing of
    // the same source, so the two are told apart and the reachability is shown.
    private string SiblingProbeCommand(IReadOnlyList<ThrowawayBind> siblings)
    {
        List<string> parts = [];
        for (int index = 0; index < siblings.Count; index++)
        {
            string suffix = index.ToString(CultureInfo.InvariantCulture);
            parts.Add($"{{ echo probe > '{siblings[index].Source}/probe'; }} 2> '{_workDirectory}/sibling{suffix}.err';");
            parts.Add($"ls '{siblings[index].Source}' > '{_workDirectory}/sibling{suffix}.listing' 2>&1;");
        }

        return string.Join(' ', parts);
    }

    // Test minor 2 (#962 delta): a covering packages throwaway without its throwaway root cannot be closed - the build plan
    // refuses, fail closed (SY-SANDBOX), naming what it cannot bind, never a silently unprotected build.
    [Fact]
    public void ACoveringThrowawayWithoutItsThrowawayRoot_FailsClosedAndNamesTheRoot()
    {
        string packages = Path.Combine(_home, Nuget, "packages");
        RestoreHome home = Prepare(packagesRoot: packages);
        RestoreHome withoutRoot = home with { ThrowawayRoot = null };
        BuildRequest request = Request(packagesRoot: packages);

        BuildSandboxException exception = RefuseBuild(request, withoutRoot);

        AssertMentions(exception, "covering packages throwaway", "throwaway root", "decision 0009");
    }

    // M-1 (#962 review): a writable root that EQUALS $HOME is refused at plan time - its later --bind would cover the
    // read-only $HOME and make all of it writable, the plant channel the amendment closes. The message names the
    // RESTORE sandbox - the one that throws it (#1023: the build plan refuses its own roots the same way and names its
    // own sandbox).
    [Fact]
    public void ARepositoryRootThatIsTheHome_FailsClosedAndNamesTheRoot()
    {
        RestoreHome home = Prepare();
        BuildRequest request = Request(repository: _home, workingDirectory: _workDirectory);

        BuildSandboxException exception = RefuseRestore(request, home);

        AssertMentions(exception, _home, "the repository", "contains it", "the restore sandbox");
    }

    // #1043: the comparison is by REAL path. A repository that is a symlink to $HOME, or to an ancestor of it, covers
    // $HOME under its real spelling while the spellings differ; both plans refuse it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARepositoryRootThatIsASymlinkToTheHomeOrAnAncestor_IsRefusedByBothPlans(bool toAncestor)
    {
        RequireLinux();
        RestoreHome home = Prepare();
        string link = Path.Combine(_root, toAncestor ? "link-to-ancestor" : "link-to-home");
        _ = Directory.CreateSymbolicLink(link, toAncestor ? _root : _home);
        BuildRequest request = Request(repository: link, workingDirectory: _workDirectory);

        BuildSandboxException restore = RefuseRestore(request, home);
        BuildSandboxException build = RefuseBuild(request, home);

        AssertMentions(restore, link, "the repository", "contains it", "the restore sandbox");
        AssertMentions(build, link, "the repository", "contains it", "the build sandbox");
    }

    // #1043: $HOME itself spelled through a link; the repository is the real home directory.
    [Fact]
    public void AHomeThatIsASymlinkToTheRepositoryRoot_IsRefusedByTheBuildPlan()
    {
        RequireLinux();
        string linkedHome = Path.Combine(_root, "linked-home");
        _ = Directory.CreateSymbolicLink(linkedHome, _home);
        RestoreHome home = Prepare() with { Home = linkedHome };

        BuildSandboxException exception = RefuseBuild(Request(repository: _home, workingDirectory: _workDirectory), home);

        AssertMentions(exception, _home, "the repository", "contains it", "the build sandbox");
    }

    // #1043: a root that cannot be resolved (a link cycle) cannot be proven apart from $HOME: fail closed.
    [Fact]
    public void AWritableRootThatCannotBeResolved_FailsClosedInBothPlans()
    {
        RequireLinux();
        RestoreHome home = Prepare();
        string first = Path.Combine(_root, "cycle-a");
        string second = Path.Combine(_root, "cycle-b");
        _ = Directory.CreateSymbolicLink(first, second);
        _ = Directory.CreateSymbolicLink(second, first);
        BuildRequest request = Request(repository: first, workingDirectory: _workDirectory);

        BuildSandboxException restore = RefuseRestore(request, home);
        BuildSandboxException build = RefuseBuild(request, home);

        AssertMentions(restore, first, "cannot be resolved", "the restore sandbox");
        AssertMentions(build, first, "cannot be resolved", "the build sandbox");
    }

    // #1043 (Opus M1): the file system root contains everything. "/" must not be tested as the prefix "//".
    [Fact]
    public void ABuildWorkingDirectoryOfTheFileSystemRoot_IsRefusedByBothPlans()
    {
        RestoreHome home = Prepare();
        BuildRequest request = Request(workingDirectory: "/");

        BuildSandboxException restore = RefuseRestore(request, home);
        BuildSandboxException build = RefuseBuild(request, home);

        AssertMentions(restore, "the build working directory", "the restore sandbox");
        AssertMentions(build, "the build working directory", "the build sandbox");
    }

    [Fact]
    public void ARepositoryThatIsASymlinkToTheFileSystemRoot_IsRefusedByBothPlans()
    {
        RequireLinux();
        RestoreHome home = Prepare();
        string link = Path.Combine(_root, "link-to-root");
        _ = Directory.CreateSymbolicLink(link, "/");
        BuildRequest request = Request(repository: link, workingDirectory: _workDirectory);

        BuildSandboxException restore = RefuseRestore(request, home);
        BuildSandboxException build = RefuseBuild(request, home);

        AssertMentions(restore, link, "the repository", "the restore sandbox");
        AssertMentions(build, link, "the repository", "the build sandbox");
    }

    // The same for a build working directory that CONTAINS $HOME: its --bind is at a shallower path than the read-only
    // $HOME and would cover it.
    [Fact]
    public void ABuildWorkingDirectoryThatContainsTheHome_FailsClosedAndNamesTheRoot()
    {
        RestoreHome home = Prepare();
        BuildRequest request = Request(workingDirectory: _root);

        BuildSandboxException exception = RefuseRestore(request, home);

        AssertMentions(exception, _root, "the build working directory");
    }

    // And for the packages root: it is writable in the restore when it lies outside $HOME, and a root at or above $HOME
    // would make the whole $HOME writable.
    [Fact]
    public void APackagesRootThatContainsTheHome_FailsClosedAndNamesTheRoot()
    {
        RestoreHome home = Prepare();
        BuildRequest request = Request(packagesRoot: _root);

        BuildSandboxException exception = RefuseRestore(request, home);

        AssertMentions(exception, _root, "the packages root");
    }

    // m-6 (#962 review): a read-only destination under a throwaway that the seed did not materialize fails closed at
    // plan time, naming the destination and the throwaway - bwrap would fail at mount time and the run would answer a
    // failed restore (SY-BUILD) instead of this named SY-SANDBOX.
    [Fact]
    public void AReadOnlyPathUnderAThrowawayTheSeedDidNotMaterialize_FailsClosedAndNamesBothPaths()
    {
        string sdk = Directory.CreateDirectory(Path.Combine(_home, Dotnet, "sdk", "10.0.106")).FullName;
        RestoreHome home = Prepare();
        BuildRequest request = Request(netCoreRoot: sdk);

        BuildSandboxException exception = RefuseRestore(request, home);

        ThrowawayBind bind = Assert.Single(home.ThrowawayBinds, entry => entry.Destination.EndsWith(Dotnet, StringComparison.Ordinal));
        AssertMentions(exception, sdk, bind.Destination, bind.Source, "did not materialize", "the restore sandbox");
    }

    // M-2: a read-only destination of the plan under $HOME that is a link is refused - bwrap resolves a bind's
    // destination on the host, so the link would land the mount outside $HOME.
    [Fact]
    public void AReadOnlyPathUnderTheHomeThatIsALink_FailsClosedAndNamesThePath()
    {
        string target = Directory.CreateDirectory(Path.Combine(_root, "sdk-target")).FullName;
        string sdk = Path.Combine(_home, "sdk");
        _ = Directory.CreateSymbolicLink(sdk, target);
        RestoreHome home = Prepare();
        BuildRequest request = Request(netCoreRoot: Path.Combine(sdk, "10.0.106"));

        BuildSandboxException exception = RefuseRestore(request, home);

        AssertMentions(exception, Path.Combine(sdk, "10.0.106"), "link", "the restore sandbox");
    }

    // M-3 (#962 review): the .nuget throwaway that covers the run's packages root IS the run's effective packages root:
    // the restore writes the packages into it, and the real root is empty of them by construction.
    [Fact]
    public void AColdNuGetThrowaway_IsTheRunsEffectivePackagesRoot()
    {
        string packages = Directory.CreateDirectory(Path.Combine(_home, Nuget, "packages")).FullName;
        RestoreHome home = Prepare(packagesRoot: packages);

        ThrowawayBind bind = Assert.Single(home.ThrowawayBinds, entry => entry.Destination.EndsWith(Nuget, StringComparison.Ordinal));
        Assert.Same(bind, home.PackagesThrowaway);
        Assert.Equal(Path.Combine(bind.Source, "packages"), home.EffectivePackagesRoot);
    }

    // The warm case keeps today's behaviour: no throwaway covers the packages root, so the host's answer stays the
    // run's root.
    [Fact]
    public void AWarmNuGetHome_HasNoEffectivePackagesRootOfItsOwn()
    {
        string packages = Directory.CreateDirectory(Path.Combine(_home, Nuget, "packages")).FullName;
        WriteUserNuGetConfig();
        RestoreHome home = Prepare(packagesRoot: packages);

        Assert.Null(home.PackagesThrowaway);
        Assert.Null(home.EffectivePackagesRoot);
    }

    // M-3: the build's sandbox mounts the run's .nuget throwaway read-only at its real $HOME path - the build loads its
    // analyzers from the packages the restore wrote into the throwaway - and the real, empty root is not bound at all.
    [Fact]
    public void TheBuildPlan_BindsTheNuGetThrowawayReadOnlyAtItsHomePath()
    {
        (string packages, RestoreHome home, BuildRequest request) = PrepareNuGetRun(createPackages: true, warm: false);

        BuildSandbox build = PlanBuild(request, home);

        Assert.DoesNotContain(packages, build.ReadOnlyPaths, StringComparer.Ordinal);
        IReadOnlyList<string> arguments = BuildArguments(build);
        List<string> list = [.. arguments];
        int bind = IndexOfReadOnlyBind(list, home.PackagesThrowaway!.Source, "the throwaway is not bound read-only.");
        Assert.Equal(Path.Combine(_home, Nuget), list[bind + 1]);
    }

    // The MAJOR (#962, the Opus final round): the build's read-only echo of the covering throwaway mounts it at its
    // $HOME/.nuget spelling only, so the throwaway's SOURCE spelling - the same inodes the echo serves - stayed
    // writable at its own path, and a repository target running before Csc could swap the policy analyzer DLLs
    // through it and put them back after the build, past the post-restore closure check. The plan closes that
    // spelling with ONE more read-only path: the throwaway root, as an identity bind - source and destination the
    // same path - in the read-only stage.
    [Fact]
    public void TheBuildPlan_BindsTheThrowawayRootReadOnlyAtItsOwnPath()
    {
        (_, RestoreHome home, BuildRequest request) = PrepareNuGetRun(createPackages: false, warm: false);

        BuildSandbox build = PlanBuild(request, home);
        IReadOnlyList<string> arguments = BuildArguments(build);
        List<string> list = [.. arguments];

        Assert.NotNull(home.ThrowawayRoot);
        string throwawayRoot = home.ThrowawayRoot;
        Assert.Contains(throwawayRoot, build.ReadOnlyPaths, StringComparer.Ordinal);
        int bind = IndexOfIdentityBind(list, throwawayRoot);
        Assert.True(bind > 0, "the throwaway root is not bound at all.");
        Assert.Equal(throwawayRoot, list[bind + 1]);
        Assert.Equal(throwawayRoot, list[bind + 2]);
        Assert.True(bind > list.LastIndexOf("--bind"), "the throwaway root is not in the read-only stage.");
    }

    // The warm .nuget case: no throwaway covers the run's packages root, so there is no source spelling to close - the
    // build plan binds no throwaway root, even though the run's other $HOME paths do have throwaways of their own.
    [Fact]
    public void AWarmBuildPlan_BindsNoThrowawayRoot()
    {
        (string packages, RestoreHome home, BuildRequest request) = PrepareNuGetRun(createPackages: true, warm: true);

        BuildSandbox build = PlanBuild(request, home);
        IReadOnlyList<string> arguments = BuildArguments(build);

        Assert.Null(home.PackagesThrowaway);
        Assert.DoesNotContain(arguments, path => path.Contains("restore-home", StringComparison.Ordinal));
    }

    // The warm case keeps the plan it had before #962: the real packages root bound read-only and no throwaway echo.
    [Fact]
    public void AWarmBuildPlan_KeepsTheRealPackagesRootAndBindsNoThrowaway()
    {
        (string packages, RestoreHome home, BuildRequest request) = PrepareNuGetRun(createPackages: true, warm: true);

        BuildSandbox build = PlanBuild(request, home);

        Assert.Contains(packages, build.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.Null(build.ReadOnlyThrowawayBinds);
    }

    // ---- #1023: the build plan's read-only home, the rows the amendment adds ----

    // The warm home: the run's own home carries a private view of the warm http-cache (here the
    // EMPTY-throwaway fallback a pre-0.11 bwrap answers) for the RESTORE. The BUILD's reduced home drops
    // it (N13 item 6): the build's NuGet writes its http-cache into the run's own directory (named by
    // NUGET_HTTP_CACHE_PATH), so the build mounts no cover at all. Nothing is writable: .dotnet and
    // .nuget mount read-only through the $HOME bind alone (no throwaway bind of either), and the real
    // cache is never bound writable.
    [Fact]
    public void AWarmHomesPaths_GetNoThrowawayAndNoHttpCacheCoverInTheBuildPlan()
    {
        string cache = CreateHttpCache();
        File.WriteAllText(Path.Combine(cache, "list.dat"), "cached");
        WarmThePathsBesideTheHttpCache();
        // .nuget's warmth is the user NuGet.Config AND the packages root's presence - the default root
        // must exist on the host or the path stays cold and its throwaway would reappear.
        _ = Directory.CreateDirectory(Path.Combine(_root, "packages"));
        RestoreHome home = Prepare();
        Assert.Empty(home.ThrowawayBinds);
        ThrowawayBind throwaway = Assert.IsType<ThrowawayBind>(home.HttpCacheThrowaway);

        BuildSandbox build = PlanBuild(Request(), home);

        Assert.NotNull(build.RestoreHome);
        RestoreHome reduced = build.RestoreHome!;
        Assert.Empty(reduced.ThrowawayBinds);
        Assert.Null(reduced.HttpCacheThrowaway);
        Assert.Null(reduced.HttpCacheOverlay);
        Assert.Empty(reduced.WritableHomeRoots!);
        List<string> list = BuildArguments(build);
        Assert.DoesNotContain("--overlay-src", list, StringComparer.Ordinal);
        Assert.DoesNotContain(Path.Combine(_home, Dotnet), list, StringComparer.Ordinal);
        Assert.DoesNotContain(Path.Combine(_home, Nuget), list, StringComparer.Ordinal);
        Assert.DoesNotContain(build.WritablePaths, path => path == cache);
        Assert.DoesNotContain(throwaway.Source, list, StringComparer.Ordinal);
        Assert.Empty(IndexesOfBind(list, "--bind", throwaway.Source, throwaway.Destination));
        Assert.DoesNotContain(cache, list.Skip(list.IndexOf(_home) + 1), StringComparer.Ordinal);
    }

    // The M-3 echo rides the REDUCED home (#1023): the build's ReadOnlyThrowawayBinds keeps the covering
    // .nuget throwaway, and the reduced RestoreHome carries the identity fields inert - the covering
    // throwaway, the effective root spelling, the throwaway root - while its writable state stays empty.
    [Fact]
    public void TheReducedBuildHome_KeepsTheEchoAndTheIdentityFields()
    {
        string packages = Directory.CreateDirectory(Path.Combine(_home, Nuget, "packages")).FullName;
        RestoreHome home = Prepare(packagesRoot: packages);

        BuildSandbox build = PlanBuild(Request(packagesRoot: packages), home);

        Assert.NotNull(home.PackagesThrowaway);
        Assert.Equal([home.PackagesThrowaway], build.ReadOnlyThrowawayBinds);
        Assert.NotNull(build.RestoreHome);
        RestoreHome reduced = build.RestoreHome;
        Assert.Same(home.PackagesThrowaway, reduced.PackagesThrowaway);
        Assert.Equal(home.EffectivePackagesRoot, reduced.EffectivePackagesRoot, StringComparer.Ordinal);
        Assert.Equal(home.ThrowawayRoot, reduced.ThrowawayRoot, StringComparer.Ordinal);
        Assert.Empty(reduced.ThrowawayBinds);
    }

    // M-1 over the BUILD's own writable roots (#1023): the repository EQUALS $HOME - the build plan
    // refuses at plan time (SY-SANDBOX), naming the root, $HOME and its writable root. The message names
    // the BUILD sandbox - the one that throws it - and not the restore's.
    [Fact]
    public void ARepositoryRootThatIsTheHome_IsRefusedInTheBuildPlan()
    {
        RestoreHome home = Prepare();
        BuildRequest request = Request(repository: _home, workingDirectory: _workDirectory);

        BuildSandboxException exception = RefuseBuild(request, home);

        AssertMentions(exception, _home, "the repository", "contains it", "the build sandbox");
        AssertNotMentions(exception, "the restore sandbox");
    }

    // The same for the build working directory that CONTAINS $HOME: its --bind would sit at a shallower
    // path than the read-only $HOME and cover it.
    [Fact]
    public void ABuildWorkingDirectoryThatContainsTheHome_IsRefusedInTheBuildPlan()
    {
        RestoreHome home = Prepare();
        BuildRequest request = Request(workingDirectory: _root);

        BuildSandboxException exception = RefuseBuild(request, home);

        AssertMentions(exception, _root, "the build working directory", "the build sandbox");
        AssertNotMentions(exception, "the restore sandbox");
    }

    // And for the third writable root of the build, the run directory: containing $HOME refuses the plan.
    [Fact]
    public void ARunDirectoryThatContainsTheHome_IsRefusedInTheBuildPlan()
    {
        RestoreHome home = Prepare();

        BuildSandboxException exception = RefuseBuild(Request(), home, _root);

        AssertMentions(exception, _root, "the run directory", "the build sandbox");
        AssertNotMentions(exception, "the restore sandbox");
    }

    // M-2 over the build's echo (#1023): the covering throwaway's $HOME/.nuget destination is a
    // read-only destination under $HOME like any other, and a link there would land the echo's mount
    // outside the read-only $HOME - the plan refuses at plan time (SY-SANDBOX), before any sandbox.
    // The home is hand-built because the prepared one refuses the link itself, earlier and in the
    // restore's own voice.
    [Fact]
    public void ALinkOnTheEchoPath_FailsClosedInTheBuildPlan()
    {
        string realNuget = Directory.CreateDirectory(Path.Combine(_root, "nuget-elsewhere")).FullName;
        string destination = Path.Combine(_home, Nuget);
        _ = Directory.CreateSymbolicLink(destination, realNuget);
        ThrowawayBind echo = new(Path.Combine(_root, "restore-home", Nuget), destination);
        RestoreHome home = new(_home, [], PackagesThrowaway: echo);

        BuildSandboxException exception = RefuseBuild(Request(packagesRoot: Path.Combine(destination, "packages")), home);

        AssertMentions(exception, echo.Destination, "link");
    }

    // M-2 over the build's identity bind (#1023): the throwaway root the plan appends runs its own link
    // walk - the same helper the read-only list's soundness pass uses - when it lies under $HOME, so a
    // link on the way refuses the plan too (SY-SANDBOX): bwrap would land the identity bind outside the
    // read-only $HOME.
    [Fact]
    public void ALinkOnTheIdentityBindPath_FailsClosedInTheBuildPlan()
    {
        string packages = Directory.CreateDirectory(Path.Combine(_home, Nuget, "packages")).FullName;
        string linkTarget = Directory.CreateDirectory(Path.Combine(_root, "restore-home-elsewhere")).FullName;
        string root = Path.Combine(_home, "restore-home");
        _ = Directory.CreateSymbolicLink(root, linkTarget);
        ThrowawayBind echo = new(Path.Combine(linkTarget, Nuget), Path.Combine(_home, Nuget));
        RestoreHome home = new(_home, [], PackagesThrowaway: echo, ThrowawayRoot: root);

        BuildSandboxException exception = RefuseBuild(Request(packagesRoot: packages), home);

        AssertMentions(exception, root, "link");
    }

    // #1070: the soundness refusals the build plan raises over its own read-only list name the BUILD
    // sandbox - the one that throws them - and never the restore's. M-2: a link on a read-only
    // destination under $HOME. The home is hand-built, so only the build plan's walk can refuse.
    [Fact]
    public void AReadOnlyPathUnderTheHomeThatIsALink_NamesTheBuildSandboxInTheBuildPlan()
    {
        string target = Directory.CreateDirectory(Path.Combine(_root, "sdk-target")).FullName;
        string sdk = Path.Combine(_home, "sdk");
        _ = Directory.CreateSymbolicLink(sdk, target);
        RestoreHome home = new(_home, []);
        BuildRequest request = Request(netCoreRoot: Path.Combine(sdk, "10.0.106"));

        BuildSandboxException exception = RefuseBuild(request, home);

        AssertMentions(exception, Path.Combine(sdk, "10.0.106"), "link", "the build sandbox");
        AssertNotMentions(exception, "the restore sandbox");
    }

    // m-6 in the build plan (#1070): the ONE throwaway the build mounts is the covering .nuget echo, read-only
    // at its $HOME spelling - a read-only path under it that the seed did not materialize would fail bwrap at
    // mount time, so the plan refuses (SY-SANDBOX), naming the build sandbox. A non-covering throwaway mounts
    // nothing in the build: the real $HOME shows the path read-only, so only the echo can refuse.
    [Fact]
    public void AReadOnlyPathUnderTheUnmaterializedEcho_NamesTheBuildSandboxInTheBuildPlan()
    {
        string seed = Directory.CreateDirectory(Path.Combine(_root, "empty-seed")).FullName;
        string destination = Path.Combine(_home, Nuget);
        ThrowawayBind echo = new(seed, destination);
        string sdk = Path.Combine(destination, "sdk");
        RestoreHome home = new(_home, [echo], PackagesThrowaway: echo);

        BuildSandboxException exception = RefuseBuild(Request(netCoreRoot: sdk), home);

        AssertMentions(exception, sdk, "did not materialize", "the build sandbox");
        AssertNotMentions(exception, "the restore sandbox");
    }

    // The converse of the row above (#1070): a NON-covering throwaway (~/.dotnet, not the .nuget echo) the seed did
    // not materialize is not what the build mounts - the real $HOME shows the path read-only - so the build plan
    // builds and refuses nothing; the restore judges the FULL run home, so it still refuses, naming itself.
    [Fact]
    public void AReadOnlyPathUnderANonCoveringUnmaterializedThrowaway_DoesNotRefuseTheBuildPlan()
    {
        string seed = Directory.CreateDirectory(Path.Combine(_root, "empty-seed")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(_home, Dotnet)).FullName;
        string sdk = Path.Combine(destination, "sdk", "10.0.106");
        ThrowawayBind bind = new(seed, destination);
        RestoreHome home = new(_home, [bind]);
        BuildRequest request = Request(netCoreRoot: sdk);

        BuildSandbox build = PlanBuild(request, home);

        Assert.Contains(sdk, build.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.NotNull(build.RestoreHome);
        Assert.Empty(build.RestoreHome.ThrowawayBinds);

        BuildSandboxException exception = RefuseRestore(request, home);

        AssertMentions(exception, sdk, destination, "did not materialize", "the restore sandbox");
    }

    // The warm http-cache's cover is the RESTORE's per-run decision; the build's home carries none (N13 item
    // 6). A read-only path under the overlay destination that the lower layer HOLDS is mounted through the
    // overlay like any root under $HOME, so the build plan builds, carries no cover and the path stays on the
    // read-only list.
    [Fact]
    public void AReadOnlyPathUnderTheHttpCacheOverlayTheLowerLayerHolds_DoesNotRefuseTheBuildPlan()
    {
        (string cache, string lower, string sdk) = CacheOtherAndSdk("holding-lower");
        _ = Directory.CreateDirectory(Path.Combine(lower, "sdk"));
        ThrowawayBind overlay = new(lower, cache);
        RestoreHome home = new(_home, [], HttpCacheOverlay: overlay);

        BuildSandbox build = PlanBuild(Request(netCoreRoot: sdk), home);

        Assert.Contains(sdk, build.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.NotNull(build.RestoreHome);
        RestoreHome reduced = build.RestoreHome;
        Assert.Null(reduced.HttpCacheOverlay);
        Assert.Null(reduced.HttpCacheThrowaway);
        Assert.Empty(reduced.ThrowawayBinds);
    }

    // The overlay's other half: when the lower layer LACKS the read-only path, the overlay cannot show it. The
    // build mounts no overlay (N13 item 6), so the BUILD plan builds; the RESTORE, which does mount it, refuses
    // with its own wording.
    [Fact]
    public void AReadOnlyPathUnderTheHttpCacheOverlayTheLowerLayerLacks_RefusesOnlyTheRestorePlan()
        => AssertCacheCoverRefusesOnlyTheRestorePlan("empty-lower", overlay: true, "warm http-cache overlay");

    // The fallback arm: the EMPTY throwaway is empty by design, so it can hold NO read-only path under the
    // cache. The restore plan refuses such a path; the build plan, which carries no cover, lets it through.
    [Fact]
    public void AReadOnlyPathUnderTheEmptyHttpCacheThrowaway_RefusesOnlyTheRestorePlan()
        => AssertCacheCoverRefusesOnlyTheRestorePlan("empty-cache", overlay: false, "warm http-cache throwaway");

    // The build's http-cache shape on a warm home whose resolved bwrap carries the overlay (>= 0.11.0): the
    // build plan carries NO overlay (N13 item 6; its NuGet writes into the run's own directory), the emitted
    // build argument list holds neither `--overlay-src` nor `--tmp-overlay`, the .dotnet and .nuget throwaways
    // are not in it either, and the real cache is bound by no --bind/--ro-bind of the gate: it stays visible
    // read-only through the $HOME bind. The restore plan of the same home keeps the overlay.
    [Fact]
    public void AWarmHomesHttpCache_IsNotMountedByTheBuildPlanAndRidesTheRestorePlan()
    {
        (string cache, string bubblewrap) = ArrangeOverlayHost();

        (string packages, RestoreHome home, ThrowawayBind overlay) = PrepareOverlayHome(bubblewrap, cache);

        BuildSandbox build = BuildSandboxPlan.For(Request(packages), _runDirectory, bubblewrap, home);

        Assert.NotNull(build.RestoreHome);
        Assert.Null(build.RestoreHome!.HttpCacheOverlay);
        Assert.Null(build.RestoreHome.HttpCacheThrowaway);
        Assert.Empty(build.RestoreHome.ThrowawayBinds);
        Assert.Equal(overlay, PlanRestore(Request(packages), home).RestoreHome!.HttpCacheOverlay);
        List<string> list = BuildArguments(build);
        Assert.DoesNotContain("--overlay-src", list, StringComparer.Ordinal);
        Assert.DoesNotContain("--tmp-overlay", list, StringComparer.Ordinal);
        Assert.DoesNotContain(Path.Combine(_home, Dotnet), list, StringComparer.Ordinal);
        Assert.DoesNotContain(Path.Combine(_home, Nuget), list, StringComparer.Ordinal);
        Assert.DoesNotContain(build.WritablePaths, path => path == cache);
        AssertNoBindOf(list, cache, "no bind of the gate may mount the real cache in the build: the overlay pair serves it alone.", "--bind", "--ro-bind");
    }

    // The law itself, live, in the BUILD sandbox (#1023): under the read-only $HOME no writable spelling
    // is left - the #961 plant channel ~/.local/bin answers the read-only refusal inside the sandbox and
    // nothing reaches the host. The listing proves the spelling is REACHABLE inside the sandbox, so the
    // refusal is the bind's and not a hidden path's. Linux only; skipped where bwrap is missing or user
    // namespaces are blocked - the row says nothing about those hosts.
    [Fact]
    public async Task AWriteUnderTheHome_IsReadOnlyInTheBuildSandboxAsync()
    {
        RequireLinuxBuild();
        string bubblewrap = await RequireUsableBubblewrapAsync();

        string bin = Directory.CreateDirectory(Path.Combine(_home, ".local", "bin")).FullName;
        await File.WriteAllTextAsync(Path.Combine(bin, "keep.txt"), "reachable", TestContext.Current.CancellationToken);
        // The build plan binds the run's packages root read-only when no throwaway covers it, and a
        // missing read-only root fails the argument build - the root must exist.
        _ = Directory.CreateDirectory(Path.Combine(_root, "packages"));
        RestoreHome home = Prepare();
        BuildSandbox build = BuildSandboxPlan.For(Request(), _runDirectory, bubblewrap, home);
        string plant = Path.Combine(_home, ".local", "bin", "plant");
        string command = $"{{ echo planted > '{plant}'; }} 2> '{_workDirectory}/plant.err'; "
            + $"ls '{bin}' > '{_workDirectory}/plant.listing' 2>&1";
        _ = await RunShellAsync(bubblewrap, build, command);
        Assert.Contains("Read-only file system", ReadProbe("plant.err"), StringComparison.Ordinal);
        Assert.Contains("keep.txt", ReadProbe("plant.listing"), StringComparison.Ordinal);
        Assert.False(File.Exists(plant), "the planted file reached the host: the build's $HOME was writable.");
    }

    // ---- #1033: the configured writable home root in the plan ----

    // The local-ci shape: a policy feed's packages directory under the home gets exactly one writable bind at its own path in
    // the restore plan, after the read-only $HOME that it nests inside.
    [Fact]
    public void AConfiguredPackagesRootUnderTheHome_IsWritableOnceAtItsOwnPathInTheRestore()
    {
        string feed = Path.Combine(_home, "ci", "feed-packages");
        _ = Directory.CreateDirectory(feed);
        RestoreHome home = Prepare(feed);

        BuildSandbox restore = PlanRestore(Request(feed), home);
        List<string> list = BuildArguments(restore);

        _ = Assert.Single(restore.WritablePaths, path => string.Equals(path, feed, StringComparison.Ordinal));
        Assert.DoesNotContain(feed, restore.ReadOnlyPaths, StringComparer.Ordinal);
        List<int> binds = IndexesOfBind(list, "--bind", feed, feed);

        _ = Assert.Single(binds);
        Assert.True(list.IndexOf(_home) < binds[0], "the writable bind must nest inside the earlier read-only $HOME bind.");
    }

    // The build's sandbox binds no writable home root: its view of the packages root is the read-only bind it already has.
    [Fact]
    public void TheBuildPlan_CarriesNoWritableHomeRoots()
    {
        string feed = Path.Combine(_home, "ci", "feed-packages");
        _ = Directory.CreateDirectory(feed);
        RestoreHome home = Prepare(feed);
        Assert.Equal([feed], home.WritableHomeRoots);

        BuildSandbox build = PlanBuild(Request(feed), home);
        BuildSandbox plain = BuildSandboxPlan.For(Request(feed), _runDirectory, AnyBubblewrap);

        Assert.All([build, plain], plan => Assert.DoesNotContain(feed, plan.WritablePaths, StringComparer.Ordinal));
        Assert.Contains(feed, build.ReadOnlyPaths, StringComparer.Ordinal);
        List<string> list = BuildArguments(build);
        AssertNoBindOf(list, feed, "the build plan must not bind the root writable.", "--bind");
    }

    // The order law: a read-only path under a writable home root stays read-only - the read-only stage comes after the writable
    // one, so its narrower bind wins. (RestoreHomeBinds refuses such a root at plan time, R1; the argument list's order is
    // still the second line of defence, pinned here on a hand-built value.)
    [Fact]
    public void AReadOnlyPathUnderAWritableHomeRoot_IsBoundAfterItSoItStaysReadOnly()
    {
        string root = Directory.CreateDirectory(Path.Combine(_home, "ci", "feed")).FullName;
        string sdk = Directory.CreateDirectory(Path.Combine(root, "sdk")).FullName;
        RestoreHome home = new(_home, [], WritableHomeRoots: [root]);

        BuildSandbox restore = PlanRestore(Request(netCoreRoot: sdk), home);
        List<string> list = BuildArguments(restore);

        int writable = IndexesOfBind(list, "--bind", root, root).DefaultIfEmpty(-1).Last();
        int readOnly = IndexOfIdentityBind(list, sdk);
        Assert.True(writable > 0, "the writable home root is not bound.");
        Assert.True(readOnly > 0, "the read-only path under the root is not bound.");
        Assert.True(writable < readOnly, "the read-only path must be bound after the writable root that holds it.");
    }

    // R2' in the plan, the FALLBACK shape (this row passes no resolved bwrap, what a pre-0.11 host answers): the warm
    // http-cache's EMPTY throwaway is mounted by the throwaway stage (a --bind from the run directory's source to the
    // real cache path), after the read-only $HOME, and no identity writable bind of the cache exists. The overlay shape
    // is pinned by the rows below.
    [Fact]
    public void AWarmHttpCache_IsMountedAsAThrowawayAndNeverAsAnIdentityWritableBind()
    {
        string cache = CreateHttpCache();
        File.WriteAllText(Path.Combine(cache, "list.dat"), "cached");
        WarmThePathsBesideTheHttpCache();
        string packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        RestoreHome home = Prepare(packages);
        ThrowawayBind throwaway = Assert.IsType<ThrowawayBind>(home.HttpCacheThrowaway);

        BuildSandbox restore = PlanRestore(Request(packages), home);
        List<string> list = BuildArguments(restore);

        Assert.DoesNotContain(cache, restore.WritablePaths, StringComparer.Ordinal);
        int mount = IndexesOfBind(list, "--bind", throwaway.Source, cache).DefaultIfEmpty(-1).Last();

        Assert.True(mount > list.IndexOf(_home), "the throwaway must be mounted inside the read-only $HOME bind.");
    }

    // ---- #1033, R2': the warm http-cache OVERLAY in the plan, the argument list and the live sandbox ----

    // The warm state of the two paths beside the HTTP cache, so a row can hold the cache warm alone.
    private void WarmThePathsBesideTheHttpCache()
    {
        _ = Directory.CreateDirectory(Path.Combine(_home, Dotnet));
        File.WriteAllText(Path.Combine(_home, Dotnet, "10.0.1.dotnetFirstUseSentinel"), "s");
        WriteUserNuGetConfig();
    }

    // R2' (the review's first new row), the argument shape on a warm host whose resolved bwrap carries the overlay
    // (>= 0.11.0): the list carries `--overlay-src <realCache> --tmp-overlay <realCache>` inside the throwaway stage -
    // nested inside the read-only $HOME bind, after the writable and throwaway binds, before the read-only stage - and
    // no bind of the gate mounts the cache from anything but the overlay pair: the real cache is the read-only lower
    // layer, the restore's writes go to the invisible tmpfs upper layer.
    [Fact]
    public void AWarmHttpCache_CarriesTheOverlayArgumentPairInTheThrowawayStage()
    {
        (string cache, string bubblewrap) = ArrangeOverlayHost();

        (_, BuildSandbox restore) = PrepareOverlayRestore(bubblewrap, cache);
        List<string> list = BuildArguments(restore);

        int overlayPair = IndexOfOverlayPair(list, cache);
        Assert.True(overlayPair > list.IndexOf(_home), "the overlay must nest inside the read-only $HOME bind.");
        Assert.True(overlayPair > list.LastIndexOf("--bind"), "the overlay must come after the writable and throwaway binds.");
        Assert.True(overlayPair < list.IndexOf("--ro-bind", overlayPair), "the overlay must come before the read-only stage.");
        Assert.DoesNotContain(cache, restore.WritablePaths, StringComparer.Ordinal);
        AssertNoBindOf(list, cache, "no bind of the gate may mount the real cache: the overlay pair serves it alone.", "--bind", "--ro-bind");
    }

    // R2' live (the review's fourth row), the law itself: a write inside the restore sandbox lands in the overlay's
    // invisible tmpfs upper layer and dies with the sandbox - the real cache on the host is unchanged, and no copy of
    // the write survives anywhere in the run's tree. The lower layer serves the real bytes inside the sandbox (the cat
    // below reads them), so a passing run proves both halves of the overlay. Linux only; skipped where bwrap is
    // missing, user namespaces are blocked, or the resolved bwrap predates the overlay - the fallback shape mounts no
    // real cache at all, so the row would say nothing there.
    [Fact]
    public async Task AWriteInsideTheSandbox_LeavesTheRealCacheUnchangedAsync()
    {
        RequireLinux();
        string bubblewrap = await RequireUsableBubblewrapAsync();

        string cache = CreateHttpCache();
        await File.WriteAllTextAsync(Path.Combine(cache, "top.dat"), "top bytes", TestContext.Current.CancellationToken);
        WarmThePathsBesideTheHttpCache();
        RequireOverlay(bubblewrap, cache);

        (string packages, RestoreHome home, ThrowawayBind overlay) = PrepareOverlayHome(bubblewrap, cache);
        BuildSandbox restore = BuildSandboxPlan.ForRestore(Request(packages), _runDirectory, bubblewrap, AnyRestoreNetwork.Programs, home);
        string command = $"{{ echo fresh > '{overlay.Destination}/fresh.dat'; cat '{overlay.Destination}/top.dat'"
            + $" > '{_workDirectory}/seen.txt'; }} 2> '{_workDirectory}/write.err'";
        _ = await RunShellAsync(bubblewrap, restore, command);
        Assert.Equal(string.Empty, ReadProbe("write.err"));
        Assert.Equal("top bytes", ReadProbe("seen.txt"));
        Assert.False(File.Exists(Path.Combine(cache, "fresh.dat")), "the write inside the sandbox reached the real cache.");
        Assert.Equal("top bytes", await File.ReadAllTextAsync(Path.Combine(cache, "top.dat"), TestContext.Current.CancellationToken));
        Assert.False(TheRunTreeHolds("fresh"), "a copy of the write survived the sandbox somewhere in the run's tree.");
    }

    // Whether any file under the run's tree holds the needle - the sync helper the live rows scan with, so the reads
    // stay out of the async test bodies (VSTHRD103).
    private bool TheRunTreeHolds(string needle)
    {
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            if (File.ReadAllText(file).Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // R2' (the review's fifth row): a link planted in the real cache pointing OUTSIDE it is not followed into any copied
    // bytes. The seed that copied link targets is deleted (delta review 2, finding 2); the overlay serves the real bytes
    // from the read-only lower layer through the sandbox's own namespace, and the plan's only spelling of the cache is
    // the overlay pair - no bind mounts a copy where a following link could land bytes into a tree the restore writes.
    [Fact]
    public void ALinkInTheRealCachePointingOutsideIt_IsNotFollowedIntoAnyCopiedBytes()
    {
        (string cache, string bubblewrap) = ArrangeOverlayHost();
        string outside = Directory.CreateDirectory(Path.Combine(_root, "outside-the-cache")).FullName;
        string secret = Path.Combine(outside, "secret.dat");
        File.WriteAllText(secret, "outside bytes");
        string planted = Path.Combine(cache, "planted.dat");
        _ = File.CreateSymbolicLink(planted, secret);
        File.WriteAllText(Path.Combine(cache, "top.dat"), "top bytes");

        (RestoreHome home, BuildSandbox restore) = PrepareOverlayRestore(bubblewrap, cache);
        List<string> list = BuildArguments(restore);

        _ = IndexOfOverlayPair(list, cache);
        AssertNoBindOf(list, cache, "no bind of the gate may mount a copy of the cache.", "--bind", "--ro-bind");

        Assert.Null(home.ThrowawayRoot);
        Assert.False(Directory.Exists(Path.Combine(_runDirectory, "restore-home")), "the warm overlay run created a tree the link's target could have been copied into.");
        Assert.Equal(secret, new FileInfo(planted).LinkTarget);
        Assert.Equal("outside bytes", File.ReadAllText(secret));
        Assert.Empty(Directory.GetFiles(_home, "secret.dat", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(cache, "secret.dat")), "the link's target was materialized inside the cache.");
    }

    // #1070's shape: the checkout, the build working directory and the run directory live under <home>/.cache while the
    // plan's packages root IS <home>/.cache (a read-only root that covers all three writable roots). Before #1473 the
    // covering entry was dropped (the early read-only $HOME bind kept its subtree read-only); since #1473 <home>/.cache is a
    // tmpfs of the sandbox's own, and a bind of the folder itself would mount the host's ~/.cache back over it, reopening the
    // sockets and FIFOs it closes: the builder refuses it (PR #1484 review minor 5), naming the bind and the closed mount,
    // and the plan's writable roots under it (binds UNDER the mount) are not what it refuses. The skip itself is pinned
    // where it still holds, under $HOME outside a closed mount (Sy11a.Gate.Tests'
    // Build_ACoveringReadOnlyPathElsewhereUnderTheHome_IsStillSkipped): a plan's trusted roots refuse a checkout inside them.
    [Fact]
    public void ACoveringReadOnlyRootThatIsTheHomeCache_IsRefusedAsABindOverTheClosedHomeCache()
    {
        RequireLinuxBuild();
        (string repository, string work, string run) = CheckoutUnderTheHomeCache();
        string cache = Path.Combine(_home, ".cache");
        RestoreHome home = new(_home, []);

        BuildSandbox build = BuildSandboxPlan.For(Request(cache, repository, work), run, AnyBubblewrap, home);

        Assert.Contains(cache, build.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.Contains(repository, build.WritablePaths, StringComparer.Ordinal);
        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => BuildArguments(build, work));
        Assert.Equal(
            $"sandbox bind {cache} is or contains {cache}, which the sandbox closes with a tmpfs under $HOME; the bind would mount the host's folder back over it and reopen the sockets and FIFOs the tmpfs closes; bind a folder under it instead (decision 0009, #1473)",
            refused.Message);
    }

    // #1070's delta MAJOR through the restore plan with a real $HOME: the working directory at or inside the packages root
    // (the restore keeps it read-only only through the read-only $HOME) or the SDK root under the home, outside the
    // repository, is refused by the RESTORE plan too, naming the restore sandbox - and by the build plan.
    [Theory]
    [InlineData("packages", "")]
    [InlineData("packages", "sy11a.analyzers/1.0.0")]
    [InlineData("dotnet", "")]
    [InlineData("dotnet", "sdk/10.0.106")]
    public void AWorkingDirectoryAtOrInsideAHomeTrustedRoot_IsRefusedByTheRestorePlanAndTheBuildPlan(string rootName, string tail)
    {
        RequireLinuxBuild();
        string root = Directory.CreateDirectory(Path.Combine(_home, Nuget, rootName)).FullName;
        string workingDirectory = tail.Length is 0 ? root : Directory.CreateDirectory(Path.Combine(root, tail)).FullName;
        BuildRequest request = rootName is "packages"
            ? Request(packagesRoot: root, workingDirectory: workingDirectory)
            : Request(workingDirectory: workingDirectory, netCoreRoot: root);
        RestoreHome home = new(_home, []);

        BuildSandboxException restore = RefuseRestore(request, home);
        BuildSandboxException build = RefuseBuild(request, home);

        AssertMentions(restore, workingDirectory, root, "the restore sandbox cannot keep", "run the gate from inside the repository");
        AssertMentions(build, workingDirectory, root, "the build sandbox cannot keep");
    }

    // Controls with the same real-home plans: a working directory inside the repository (here under the home) and one
    // outside every trusted root and outside $HOME build both plans.
    [Fact]
    public void AWorkingDirectoryInTheRepositoryOrOutsideEveryTrustedRoot_IsAllowedWithARealHome()
    {
        RequireLinuxBuild();
        (string repository, string work, string run) = CheckoutUnderTheHomeCache();
        string packages = Directory.CreateDirectory(Path.Combine(_home, Nuget, "packages")).FullName;
        string elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        RestoreHome home = new(_home, []);

        foreach (string workingDirectory in new[] { work, elsewhere })
        {
            BuildRequest request = Request(packages, repository, workingDirectory);

            BuildSandbox restore = BuildSandboxPlan.ForRestore(request, run, AnyBubblewrap, AnyRestoreNetwork.Programs, home);
            BuildSandbox build = BuildSandboxPlan.For(request, run, AnyBubblewrap, home);

            Assert.Contains(workingDirectory, restore.WritablePaths, StringComparer.Ordinal);
            Assert.Contains(workingDirectory, build.WritablePaths, StringComparer.Ordinal);
        }
    }

    // #1043 through #1023: $HOME is reached through a symlinked parent (HOME = <link>/home, link -> the fixture root) and
    // the process runs from the REAL home's .local/bin (getcwd is a real path). The unresolved names differ, the real
    // paths do not: both plans refuse, naming the working directory.
    [Fact]
    public void AWorkingDirectoryUnderTheRealHomeReachedThroughASymlinkedParent_IsRefusedByBothPlans()
    {
        RequireLinuxBuild();
        string link = Path.Combine(AppContext.BaseDirectory, "home-link-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateSymbolicLink(link, _root);
        try
        {
            string workingDirectory = Directory.CreateDirectory(Path.Combine(_home, ".local", "bin")).FullName;
            RestoreHome home = new(Path.Combine(link, "home"), []);
            BuildRequest request = Request(workingDirectory: workingDirectory);

            BuildSandboxException restore = RefuseRestore(request, home);
            BuildSandboxException build = RefuseBuild(request, home);

            AssertMentions(restore, workingDirectory);
            AssertMentions(build, workingDirectory);
        }
        finally
        {
            File.Delete(link);
        }
    }

    // The fail-closed arm (#1070): a covering read-only root OUTSIDE the early read-only $HOME bind has no
    // other protection, so it cannot be dropped, and keeping it would shadow the writable root - the argument
    // builder refuses (SY-SANDBOX), naming both the root and the $HOME bind. Here the packages root is the
    // fixture root, an ancestor of both $HOME and the repository.
    [Fact]
    public void ACoveringReadOnlyRootOutsideTheHome_FailsClosedAndNamesBothPaths()
    {
        RequireLinuxBuild();
        RestoreHome home = new(_home, []);
        BuildSandbox build = PlanBuild(Request(_root), home);
        Assert.Contains(_root, build.ReadOnlyPaths, StringComparer.Ordinal);

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildArguments(build));

        AssertMentions(exception, _root, _home, "covers the writable root");
    }

    // Control (#1070), a read-only root that covers NO writable root stays bound. Ordinary layout: the packages
    // root lies outside the plan's $HOME and the repository is a sibling of it.
    [Fact]
    public void AReadOnlyRootThatCoversNoWritableRoot_StaysBound()
    {
        RequireLinuxBuild();
        string packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        RestoreHome home = new(_home, []);

        BuildSandbox build = PlanBuild(Request(packages), home);
        List<string> list = BuildArguments(build);

        Assert.True(IndexOfIdentityBind(list, packages) > 0, "the packages root is no longer bound read-only.");
    }

    // Control (#1070), the checkout under <home>/.cache but a packages root beside it (<home>/.nuget/packages),
    // which covers no writable root: it stays bound read-only, the drop is only for a covering entry.
    [Fact]
    public void AReadOnlyRootBesideTheCheckoutUnderTheHome_StaysBound()
    {
        RequireLinuxBuild();
        (string repository, string work, string run) = CheckoutUnderTheHomeCache();
        string packages = Directory.CreateDirectory(Path.Combine(_home, Nuget, "packages")).FullName;
        RestoreHome home = new(_home, []);

        BuildSandbox build = BuildSandboxPlan.For(Request(packages, repository, work), run, AnyBubblewrap, home);
        List<string> list = BuildArguments(build, work);

        Assert.True(IndexOfIdentityBind(list, packages) > IndexOfWritableBind(list, repository), "the packages root must stay bound read-only after the writable roots.");
        Assert.True(IndexOfWritableBind(list, repository) > 0, "the repository is not bound writable.");
    }

    // The checkout, the build working directory and the run directory under <home>/.cache - the 2026-11-01 shape.
    private (string Repository, string Work, string Run) CheckoutUnderTheHomeCache()
    {
        string cache = Path.Combine(_home, ".cache");
        string repository = Directory.CreateDirectory(Path.Combine(cache, "checkout")).FullName;
        string work = Directory.CreateDirectory(Path.Combine(repository, "work")).FullName;
        string run = Directory.CreateDirectory(Path.Combine(cache, "run")).FullName;
        return (repository, work, run);
    }

    // The index of the writable bind of one path - the "--bind" whose source and destination are that path.
    private static int IndexOfWritableBind(List<string> list, string path)
        => IndexesOfBind(list, "--bind", path, path).DefaultIfEmpty(-1).First();

    // The index of the identity bind of one path in the built argument list - the "--ro-bind" whose source and
    // destination are the same path - or -1 when the list carries none.
    private static int IndexOfIdentityBind(List<string> list, string path)
        => IndexesOfBind(list, "--ro-bind", path, path).DefaultIfEmpty(-1).First();

    // The built argument list of one sandbox: the dotnet build the fixture runs, in the given (default: the fixture's) work directory.
    private List<string> BuildArguments(BuildSandbox sandbox, string? workDirectory = null)
        => [.. BuildSandboxArguments.Build(sandbox, workDirectory ?? _workDirectory, "/usr/bin/dotnet", ["build"])];

    private BuildSandboxException RefuseBuild(BuildRequest request, RestoreHome home, string? runDirectory = null)
        => Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.For(request, runDirectory ?? _runDirectory, AnyBubblewrap, home));

    private BuildSandboxException RefuseRestore(BuildRequest request, RestoreHome home)
        => Assert.Throws<BuildSandboxException>(() => PlanRestore(request, home));

    private static void AssertMentions(BuildSandboxException exception, params string[] fragments)
    {
        foreach (string fragment in fragments)
        {
            Assert.Contains(fragment, exception.Message, StringComparison.Ordinal);
        }
    }

    private static void AssertNotMentions(BuildSandboxException exception, string fragment)
        => Assert.DoesNotContain(fragment, exception.Message, StringComparison.Ordinal);

    // The indexes of every `<flag> <source> <destination>` triple in the built argument list, in order.
    private static List<int> IndexesOfBind(List<string> list, string flag, string source, string destination)
    {
        List<int> indexes = [];
        for (int index = 0; index < list.Count - 2; index++)
        {
            if (list[index] == flag
                && string.Equals(list[index + 1], source, StringComparison.Ordinal)
                && string.Equals(list[index + 2], destination, StringComparison.Ordinal))
            {
                indexes.Add(index);
            }
        }

        return indexes;
    }

    // No bind of the given flags names the path as source or destination.
    private static void AssertNoBindOf(List<string> list, string path, string message, params string[] flags)
    {
        for (int index = 0; index < list.Count - 2; index++)
        {
            Assert.False(flags.Contains(list[index]) && (list[index + 1] == path || list[index + 2] == path), message);
        }
    }

    // The index of the `--overlay-src <cache> --tmp-overlay <cache>` pair, asserted to be there.
    private static int IndexOfOverlayPair(List<string> list, string cache)
    {
        int overlayPair = list.IndexOf("--overlay-src");
        Assert.True(overlayPair > 0, "the overlay pair is not in the argument list.");
        Assert.Equal([cache, "--tmp-overlay", cache], list.GetRange(overlayPair + 1, 3));
        return overlayPair;
    }

    // The index of the read-only bind of the source in the built argument list, asserted to be there.
    private static int IndexOfReadOnlyBind(List<string> list, string source, string message)
    {
        int bind = list.IndexOf(source);
        Assert.True(bind > 0 && list[bind - 1] is "--ro-bind", message);
        return bind;
    }

    // The sandboxed shell command of the build or restore plan, run in bwrap: it must exit 0; the combined output comes back.
    // These rows pin mounts, so bwrap starts alone even for a restore plan (#1438 part b): its own network rides on bwrap's
    // list (the user-namespace mapping, the resolv.conf bind), and the setpriv, unshare and pasta chain in front of it is not run here.
    private async Task<string> RunShellAsync(string bubblewrap, BuildSandbox sandbox, string command)
    {
        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(sandbox, _workDirectory, "/bin/sh", ["-c", command]);
        (int exitCode, string output) = await RunBwrapAsync(bubblewrap, arguments);
        Assert.True(exitCode is 0, "the sandboxed command failed." + Environment.NewLine + output);
        return output;
    }

    // The warm host's overlay home and the restore plan built over it with the resolved bwrap.
    private (RestoreHome Home, BuildSandbox Restore) PrepareOverlayRestore(string bubblewrap, string cache)
    {
        (string packages, RestoreHome home, _) = PrepareOverlayHome(bubblewrap, cache);
        return (home, BuildSandboxPlan.ForRestore(Request(packages), _runDirectory, bubblewrap, AnyRestoreNetwork.Programs, home));
    }

    // The warm host's http-cache and its resolved bwrap, which carries the overlay (skips where the host has none).
    private (string Cache, string Bubblewrap) ArrangeOverlayHost()
    {
        RequireLinux();
        string cache = CreateHttpCache();
        File.WriteAllText(Path.Combine(cache, "list.dat"), "cached");
        WarmThePathsBesideTheHttpCache();
        string bubblewrap = RequireBubblewrap();
        RequireOverlay(bubblewrap, cache);
        return (cache, bubblewrap);
    }

    private string RequireBubblewrap()
    {
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(_repository);
        Assert.SkipUnless(resolution is { Refused: null, Path: { } }, "bwrap is not on a trusted PATH entry of this host");
        return resolution.Path;
    }

    private async Task<string> RequireUsableBubblewrapAsync()
    {
        string bubblewrap = RequireBubblewrap();
        if (!await BuildSandboxProbe.IsAvailableAsync(bubblewrap, BuildSandboxProbe.ProbeTimeout, TestContext.Current.CancellationToken))
        {
            Assert.Skip("bwrap is missing or user namespaces are blocked on this host.");
        }

        return bubblewrap;
    }

    private static void RequireOverlay(string bubblewrap, string cache)
    {
        Assert.SkipUnless(
            BuildSandboxProbe.SupportsTmpOverlay(bubblewrap) && BuildSandboxProbe.TmpOverlayProbeSucceeds(bubblewrap, cache),
            "this host's bwrap predates the http-cache overlay (0.11.0) or fails its setup probe; the run takes the empty-throwaway fallback");
    }

    // The warm host's run home with the resolved bwrap: its packages root and the http-cache overlay the plan carries.
    private (string Packages, RestoreHome Home, ThrowawayBind Overlay) PrepareOverlayHome(string bubblewrap, string cache)
    {
        string packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        RestoreHome home = Prepare(packages, bubblewrap);
        ThrowawayBind overlay = Assert.IsType<ThrowawayBind>(home.HttpCacheOverlay);
        Assert.Equal([cache, cache], [overlay.Source, overlay.Destination]);
        Assert.Null(home.HttpCacheThrowaway);
        return (packages, home, overlay);
    }

    private string CreateHttpCache()
        => Directory.CreateDirectory(Path.Combine(_home, ".local", "share", "NuGet", "http-cache")).FullName;

    private void WriteUserNuGetConfig()
    {
        _ = Directory.CreateDirectory(Path.Combine(_home, Nuget, "NuGet"));
        File.WriteAllText(Path.Combine(_home, Nuget, "NuGet", "NuGet.Config"), "<configuration />");
    }

    private BuildSandbox PlanBuild(BuildRequest request, RestoreHome home)
        => BuildSandboxPlan.For(request, _runDirectory, AnyBubblewrap, home);

    private BuildSandbox PlanRestore(BuildRequest request, RestoreHome home)
        => BuildSandboxPlan.ForRestore(request, _runDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home);

    // The run of the default NuGet packages root under the cold fixture home: the root (made on the host or not, with the
    // user NuGet.Config in place or not), the prepared home and the request that names it.
    private (string Packages, RestoreHome Home, BuildRequest Request) PrepareNuGetRun(bool createPackages, bool warm)
    {
        string packages = Path.Combine(_home, Nuget, "packages");
        if (createPackages)
        {
            _ = Directory.CreateDirectory(packages);
        }

        if (warm)
        {
            WriteUserNuGetConfig();
        }

        return (packages, Prepare(packagesRoot: packages), Request(packagesRoot: packages));
    }

    // A cache directory under the home, a second directory by the given name in the fixture root, and the SDK path under the cache.
    private (string Cache, string Other, string Sdk) CacheOtherAndSdk(string otherName)
    {
        string cache = Directory.CreateDirectory(Path.Combine(_home, ".cache", "http")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(_root, otherName)).FullName;
        return (cache, other, Path.Combine(cache, "sdk"));
    }

    // A read-only path under a warm http-cache cover that holds nothing at it: the restore plan, which mounts the cover, refuses
    // naming the cover and the restore sandbox; the build plan, which mounts none, builds.
    private void AssertCacheCoverRefusesOnlyTheRestorePlan(string otherName, bool overlay, string cover)
    {
        (string cache, string other, string sdk) = CacheOtherAndSdk(otherName);
        ThrowawayBind bind = new(other, cache);
        RestoreHome home = overlay ? new(_home, [], HttpCacheOverlay: bind) : new(_home, [], HttpCacheThrowaway: bind);

        BuildSandbox build = PlanBuild(Request(netCoreRoot: sdk), home);
        BuildSandboxException exception = RefuseRestore(Request(netCoreRoot: sdk), home);

        Assert.Contains(sdk, build.ReadOnlyPaths, StringComparer.Ordinal);
        AssertMentions(exception, sdk, cover, "the restore sandbox");
    }

    // The plan of the run: the fixture home is cold, so every path gets a throwaway. `bubblewrapPath` is the seam
    // production feeds the resolved decision path into (#951) - null, a hand-built caller, skips the R2' gate and
    // always takes the empty-throwaway fallback for the warm http-cache.
    private RestoreHome Prepare(string? packagesRoot = null, string? bubblewrapPath = null)
    {
        using EnvironmentScope scope = new(("HOME", _home));
        return RestoreHomeBinds.Prepare(Request(packagesRoot), _runDirectory, runDirectory: null, bubblewrapPath);
    }

    private BuildRequest Request(
        string? packagesRoot = null,
        string? repository = null,
        string? workingDirectory = null,
        string? netCoreRoot = null)
    {
        string dotnet = RealPackages.RealDotnet();
        string repo = repository ?? _repository;

        // The default packages root lies outside the fixture home, so the plans pin it by its identity (#1417): it exists.
        return BuildRequestBuilder.Full(
            repo,
            dotnet,
            new TrustRoots(packagesRoot ?? Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName, netCoreRoot ?? Path.GetDirectoryName(dotnet) ?? dotnet, sdkVersion: null, repo),
            workingDirectory: workingDirectory ?? repo);
    }

    private static async Task<(int ExitCode, string Output)> RunBwrapAsync(string bubblewrap, IReadOnlyList<string> arguments)
    {
        ProcessStartInfo startInfo = new(bubblewrap)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = new() { StartInfo = startInfo };
        using DedicatedThreadProcessStarter.ProcessStartLease? lease = await DedicatedThreadProcessStarter.StartAsync(process);
        Assert.NotNull(lease);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await stdout + await stderr);
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the restore sandbox is Linux only");

    private static void RequireLinuxBuild() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
}
