using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1404: both plans bind the repository and the run directory writable by their own spelling, and every sandbox that
/// reuses a plan (the build's retry, the restore's retry, every graph read after the first) resolves that spelling again.
/// Their parents may lie outside every writable root and still be writable to the sandboxed code (<c>&lt;root&gt;/vt/w/repo</c>:
/// the first sandbox swaps <c>w</c> for a link to <c>$HOME/.config</c>, which holds a <c>repo</c>), so the plans refuse a
/// repository or run directory whose real path is not its spelling, and so does every recheck before a reused plan. The
/// swap is done on the host, the way the first sandbox's code would; the swap target exists like any config folder.
/// #1409: the restore plan binds a packages root outside $HOME writable by its spelling too, so it is held to the same
/// rule at plan time and before every reused restore plan; a root under $HOME is not. #1416: the build plan with a $HOME binds
/// that root read-only by its spelling and trusts what the closure check verified there, so it and its retry recheck hold it
/// to the same rule; the build plan without a $HOME plan does not.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
public sealed class BoundRootSpellingPlanTests : IDisposable
{
    // Any path pins the plan lists: the bwrap the sandbox carries is stamped unchanged, never built by the plan (#951).
    private const string AnyBubblewrap = "/usr/bin/bwrap";

    private const string TheBuild = "build";

    private const string TheRestore = "restore";

    private const string TheRepository = "repository";

    private const string TheRunDirectory = "run directory";

    private const string TheLinkIsTheRoot = "root";

    private const string TheLinkIsAParent = "parent";

    private const string TheRetry = "retry";

    private const string TheNextGraphRead = "next graph read";

    private const string TheUnderHomeControl = "under $HOME";

    private const string TheRealRootControl = "real root";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-boundroot-").FullName;

    private string Home => Path.Combine(_root, "home");

    private string RealHome => PathHelper.ResolveFinal(Home)!;

    // The run directory of the repository rows: beside the repository, outside $HOME and the temp root.
    private string RunDirectory => Path.Combine(_root, "run");

    // The repository of the swap rows, under a parent (<root>/vt/w) outside every writable root of the plan.
    private string SwappableRepository => Path.Combine(_root, "vt", "w", "repo");

    // The run directory of the run-directory swap rows, under a parent (<root>/rp/w) outside every writable root.
    private string SwappableRunDirectory => Path.Combine(_root, "rp", "w", "run");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // Row 1: the build plan (with the run's $HOME plan or without one) is made, the first build swaps the repository's
    // parent for a link into $HOME, and the build retry's recheck over that plan refuses the repository, naming where its
    // spelling now resolves. The working directory lies inside the repository, so no working-directory rule meets it first.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheBuildRetryRecheck_ARepositoryWhoseParentWasSwappedIntoTheHome_IsRefused(bool withHome)
    {
        RequireLinux();
        BuildRequest request = ArrangeRepositorySwap();
        BuildSandbox plan = BuildSandboxPlan.For(request, RunDirectory, AnyBubblewrap, withHome ? new RestoreHome(Home, []) : null);
        SwapTheParentOfABoundRoot(plan, SwappableRepository);

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.RecheckBuildWorkingDirectory(request, RunDirectory, plan));

        AssertMentions(
            exception,
            $"the repository {SwappableRepository} resolves to {Path.Combine(RealHome, ".config", "repo")}, not to its own spelling",
            "the build sandbox",
            "#1404");
    }

    // Row 2: the restore's plan is made, its first attempt swaps the repository's parent, and the restore retry's recheck
    // refuses the repository before the retry.
    [Fact]
    public void TheRestoreRetryRecheck_ARepositoryWhoseParentWasSwappedIntoTheHome_IsRefused()
    {
        RequireLinux();
        BuildRequest request = ArrangeRepositorySwap();
        RestoreHome home = new(Home, []);
        BuildSandbox plan = BuildSandboxPlan.ForRestore(request, RunDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home);
        SwapTheParentOfABoundRoot(plan, SwappableRepository);

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => RestoreHomeBinds.RecheckBeforeRetry(request, RunDirectory, home, plan));

        Assert.StartsWith("before the restore's retry: ", exception.Message, StringComparison.Ordinal);
        AssertMentions(
            exception,
            $"the repository {SwappableRepository} resolves to {Path.Combine(RealHome, ".config", "repo")}, not to its own spelling",
            "the restore sandbox",
            "#1404");
    }

    // Row 4: the run directory <root>/rp/w/run, the working directory inside the repository; the first sandbox swaps
    // <root>/rp/w for a link to $HOME/.config, which holds a run, and both retry rechecks refuse the run directory.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void TheRetryRecheck_ARunDirectoryWhoseParentWasSwappedIntoTheHome_IsRefused(string plan)
    {
        RequireLinux();
        BuildRequest request = ArrangeRunDirectorySwap();
        RestoreHome home = new(Home, []);
        BuildSandbox sandbox = plan is TheBuild
            ? BuildSandboxPlan.For(request, SwappableRunDirectory, AnyBubblewrap, home)
            : BuildSandboxPlan.ForRestore(request, SwappableRunDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home);
        SwapTheParentOfABoundRoot(sandbox, SwappableRunDirectory);

        BuildSandboxException exception = RecheckRefuses(plan, request, home, sandbox);

        AssertMentions(
            exception,
            $"the run directory {SwappableRunDirectory} resolves to {Path.Combine(RealHome, ".config", "run")}, not to its own spelling",
            $"the {plan} sandbox",
            "#1404");
    }

    // Row 5: at plan time, a repository spelled through a link outside every root (<root>/rl -> <root>/rreal) or a run
    // directory spelled through one (<root>/rrl -> <root>/rrunreal) resolves elsewhere than its spelling: both plans
    // refuse it, naming the real path.
    [Theory]
    [InlineData(TheBuild, TheRepository)]
    [InlineData(TheRestore, TheRepository)]
    [InlineData(TheBuild, TheRunDirectory)]
    [InlineData(TheRestore, TheRunDirectory)]
    public void ARootSpelledThroughALinkOutsideEveryRoot_IsRefusedByBothPlans(string plan, string what)
    {
        RequireLinux();
        string spelled;
        string real;
        BuildRequest request;
        string runDirectory;
        if (what is TheRepository)
        {
            real = Directory.CreateDirectory(Path.Combine(_root, "rreal", "repo")).FullName;
            _ = Directory.CreateSymbolicLink(Path.Combine(_root, "rl"), Path.Combine(_root, "rreal"));
            spelled = Path.Combine(_root, "rl", "repo");
            _ = Directory.CreateDirectory(Path.Combine(spelled, "sub"));
            request = Request(spelled, Path.Combine(spelled, "sub"));
            runDirectory = Directory.CreateDirectory(RunDirectory).FullName;
        }
        else
        {
            real = Directory.CreateDirectory(Path.Combine(_root, "rrunreal", "run")).FullName;
            _ = Directory.CreateSymbolicLink(Path.Combine(_root, "rrl"), Path.Combine(_root, "rrunreal"));
            spelled = Path.Combine(_root, "rrl", "run");
            string repository = Directory.CreateDirectory(Path.Combine(_root, "repo", "sub")).Parent!.FullName;
            request = Request(repository, Path.Combine(repository, "sub"));
            runDirectory = spelled;
        }

        RestoreHome home = new(Home, []);
        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => plan is TheBuild
            ? BuildSandboxPlan.For(request, runDirectory, AnyBubblewrap, home)
            : BuildSandboxPlan.ForRestore(request, runDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home));

        AssertMentions(exception, $"the {what} {spelled} resolves to {PathHelper.ResolveFinal(real)}, not to its own spelling", $"the {plan} sandbox", "#1404");
    }

    // Row 7, the control of the repository rows: unswapped, the same fixture plans both sandboxes and passes every recheck -
    // the build retry's (with and without the $HOME plan), the restore retry's and the next graph read's.
    [Fact]
    public void AnUnswappedRepository_PassesEveryRecheck()
    {
        RequireLinux();
        BuildRequest request = ArrangeRepositorySwap();
        RestoreHome home = new(Home, []);
        BuildSandbox withHome = BuildSandboxPlan.For(request, RunDirectory, AnyBubblewrap, home);
        BuildSandbox withoutHome = BuildSandboxPlan.For(request, RunDirectory, AnyBubblewrap, home: null);
        BuildSandbox restore = BuildSandboxPlan.ForRestore(request, RunDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home);

        BuildSandboxPlan.RecheckBuildWorkingDirectory(request, RunDirectory, withHome);
        BuildSandboxPlan.RecheckBuildWorkingDirectory(request, RunDirectory, withoutHome);
        RestoreHomeBinds.RecheckBeforeRetry(request, RunDirectory, home, restore);
        RestoreHomeBinds.RecheckBeforeNextGraphRead(request, RunDirectory, home, restore);

        Assert.Contains(SwappableRepository, restore.WritablePaths, StringComparer.Ordinal);
        Assert.Contains(RunDirectory, withHome.WritablePaths, StringComparer.Ordinal);
    }

    // The control of the run-directory rows: unswapped, both plans are made and both retry rechecks pass.
    [Fact]
    public void AnUnswappedRunDirectory_PassesBothRetryRechecks()
    {
        RequireLinux();
        BuildRequest request = ArrangeRunDirectorySwap();
        RestoreHome home = new(Home, []);
        BuildSandbox restore = PlanRestore(request, SwappableRunDirectory, home);
        BuildSandbox build = BuildSandboxPlan.For(request, SwappableRunDirectory, AnyBubblewrap, home);

        BuildSandboxPlan.RecheckBuildWorkingDirectory(request, SwappableRunDirectory, build);
        RestoreHomeBinds.RecheckBeforeRetry(request, SwappableRunDirectory, home, restore);

        Assert.Contains(SwappableRunDirectory, build.WritablePaths, StringComparer.Ordinal);
    }

    // #1409, row (a): the restore plan binds a packages root outside $HOME writable by its spelling, so a root reached
    // through a link - the root itself (<root>/pe -> <root>/pereal) or a parent (<root>/pl -> <root>/plreal, the root
    // <root>/pl/pk) - is refused at plan time, with the run's $HOME plan or without one, naming the real path and the fix.
    [Theory]
    [InlineData(TheLinkIsTheRoot, true)]
    [InlineData(TheLinkIsAParent, true)]
    [InlineData(TheLinkIsTheRoot, false)]
    public void TheRestorePlan_AnOutsidePackagesRootReachedThroughALink_IsRefused(string shape, bool withHome)
    {
        RequireLinux();

        (BuildSandboxException exception, string spelled, string real, _) = RefusePlanOverALinkedPackagesRoot(
            shape, request => BuildSandboxPlan.ForRestore(request, SwappableRunDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, withHome ? new RestoreHome(Home, []) : null));

        AssertMentions(
            exception,
            $"the packages root {spelled} resolves to {real}, not to its own spelling",
            "the restore sandbox binds it writable",
            "point NUGET_PACKAGES at that real path",
            "#1404");
    }

    // #1409, row (b): the packages root <root>/pp/w/pk is a real directory at plan time; the first sandbox swaps its
    // parent <root>/pp/w for a link to another tree the user can write (outside $HOME, or $HOME/other-repo), which holds a
    // pk. Neither the writable-root nor the home-state refusal meets that target; the spelling rule refuses it, before the
    // restore's retry and before the next graph read.
    [Theory]
    [InlineData(TheRetry, false)]
    [InlineData(TheRetry, true)]
    [InlineData(TheNextGraphRead, false)]
    [InlineData(TheNextGraphRead, true)]
    public void TheRestoreRechecks_AnOutsidePackagesRootWhoseParentWasSwapped_IsRefused(string recheck, bool intoTheHome)
    {
        RequireLinux();
        string packagesRoot = Directory.CreateDirectory(Path.Combine(_root, "pp", "w", "pk")).FullName;
        string target = Directory.CreateDirectory(intoTheHome ? Path.Combine(Home, "other-repo", "pk") : Path.Combine(_root, "other", "pk")).Parent!.FullName;
        BuildRequest request = ArrangeRunDirectorySwap(packagesRoot);
        RestoreHome home = new(Home, []);
        BuildSandbox plan = BuildSandboxPlan.ForRestore(request, SwappableRunDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home);
        Assert.Contains(packagesRoot, plan.WritablePaths, StringComparer.Ordinal);
        string parent = Path.GetDirectoryName(packagesRoot)!;
        Directory.Move(parent, parent + ".moved");
        _ = Directory.CreateSymbolicLink(parent, target);

        BuildSandboxException exception = RecheckRefuses(recheck, request, home, plan);

        Assert.StartsWith(recheck is TheRetry ? "before the restore's retry: " : "before the next graph read: ", exception.Message, StringComparison.Ordinal);
        AssertMentions(
            exception,
            $"the packages root {packagesRoot} resolves to {Path.Combine(PathHelper.ResolveFinal(target)!, "pk")}, not to its own spelling",
            "point NUGET_PACKAGES at that real path",
            "#1404");
    }

    // #1416: the build plan with the run's $HOME binds the outside-$HOME packages root read-only by its spelling, and the
    // closure check verified the tree that spelling led to, so a root reached through a linked parent is refused at plan time,
    // naming the real path and the fix; the build plan without a $HOME plan (the probe, the decision-time plan) checks nothing
    // and is made. Renamed from ThePackagesRootSpellingRule_LeavesTheBuildPlanAndAnUnderHomeRootAlone(control: "build plan"),
    // which pinned the acceptance #1416 removed.
    [Fact]
    public void TheBuildPlanWithAHome_AnOutsidePackagesRootReachedThroughALinkedParent_IsRefused()
    {
        RequireLinux();

        (BuildSandboxException exception, string spelled, string real, BuildRequest request) = RefusePlanOverALinkedPackagesRoot(
            TheLinkIsAParent, request => BuildSandboxPlan.For(request, SwappableRunDirectory, AnyBubblewrap, new RestoreHome(Home, [])));

        AssertBuildPackagesRootRefusal(exception, spelled, real);
        BuildSandbox buildWithoutHome = BuildSandboxPlan.For(request, SwappableRunDirectory, AnyBubblewrap, home: null);
        BuildSandboxPlan.RecheckBuildWorkingDirectory(request, SwappableRunDirectory, buildWithoutHome);
        Assert.DoesNotContain(spelled, buildWithoutHome.WritablePaths, StringComparer.Ordinal);
    }

    // #1416, before the build retry: the outside-$HOME packages root <root>/pp/w/pk is real at plan time; the first build
    // swaps its parent <root>/pp/w for a link to another tree holding a pk, and the retry's recheck refuses it.
    [Fact]
    public void TheBuildRetryRecheck_AnOutsidePackagesRootWhoseParentWasSwapped_IsRefused()
    {
        RequireLinux();
        string packagesRoot = Directory.CreateDirectory(Path.Combine(_root, "pp", "w", "pk")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(_root, "other", "pk")).Parent!.FullName;
        BuildRequest request = ArrangeRunDirectorySwap(packagesRoot);
        BuildSandbox plan = BuildSandboxPlan.For(request, SwappableRunDirectory, AnyBubblewrap, new RestoreHome(Home, []));
        BuildSandboxPlan.RecheckBuildWorkingDirectory(request, SwappableRunDirectory, plan);
        string parent = Path.GetDirectoryName(packagesRoot)!;
        Directory.Move(parent, parent + ".moved");
        _ = Directory.CreateSymbolicLink(parent, target);

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.RecheckBuildWorkingDirectory(request, SwappableRunDirectory, plan));

        AssertBuildPackagesRootRefusal(exception, packagesRoot, Path.Combine(PathHelper.ResolveFinal(target)!, "pk"));
    }

    // #1409, row (c), the controls: a root spelled under $HOME is the writable-home-root path's (RestoreHomeBinds), so the
    // restore plan and both restore rechecks do not judge its spelling; and the unswapped real root of row (b) passes both
    // restore rechecks.
    [Theory]
    [InlineData(TheUnderHomeControl)]
    [InlineData(TheRealRootControl)]
    public void ThePackagesRootSpellingRule_LeavesAnUnderHomeRootAndARealRootAlone(string control)
    {
        RequireLinux();
        RestoreHome home = new(Home, []);
        string packagesRoot = control is TheUnderHomeControl
            ? ArrangeLinkedPackagesRoot(Directory.CreateDirectory(Home).FullName, TheLinkIsAParent).Spelled
            : Directory.CreateDirectory(Path.Combine(_root, "pp", "w", "pk")).FullName;
        BuildRequest request = ArrangeRunDirectorySwap(packagesRoot);

        BuildSandbox restore = BuildSandboxPlan.ForRestore(request, SwappableRunDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home);
        RestoreHomeBinds.RecheckBeforeRetry(request, SwappableRunDirectory, home, restore);
        RestoreHomeBinds.RecheckBeforeNextGraphRead(request, SwappableRunDirectory, home, restore);
        Assert.Equal(control is TheRealRootControl, restore.WritablePaths.Contains(packagesRoot, StringComparer.Ordinal));
    }

    private static void AssertBuildPackagesRootRefusal(BuildSandboxException exception, string spelled, string real)
    {
        AssertMentions(
            exception,
            $"the packages root {spelled} resolves to {real}, not to its own spelling",
            "the build sandbox binds it read-only by that spelling in every sandbox of the plan, and the gate trusts what the closure check verified there",
            "point NUGET_PACKAGES at that real path (#1416)",
            "#1404");
    }

    // A packages root outside $HOME reached through a link of `shape` (ArrangeLinkedPackagesRoot), and the refusal of the plan
    // `plan` makes for it: the refusal, the spelling, its real path and the request.
    private (BuildSandboxException Exception, string Spelled, string Real, BuildRequest Request) RefusePlanOverALinkedPackagesRoot(
        string shape, Func<BuildRequest, BuildSandbox> plan)
    {
        (string spelled, string real) = ArrangeLinkedPackagesRoot(_root, shape);
        BuildRequest request = ArrangeRunDirectorySwap(spelled);
        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => plan(request));
        return (exception, spelled, real, request);
    }

    // A packages root under `under` reached through a link: the root itself (<under>/pe -> <under>/pereal) or its parent
    // (<under>/pl -> <under>/plreal, the root <under>/pl/pk). Returns the spelling and its real path.
    private static (string Spelled, string Real) ArrangeLinkedPackagesRoot(string under, string shape)
    {
        if (shape is TheLinkIsTheRoot)
        {
            string realRoot = Directory.CreateDirectory(Path.Combine(under, "pereal")).FullName;
            string link = Directory.CreateSymbolicLink(Path.Combine(under, "pe"), realRoot).FullName;
            return (link, PathHelper.ResolveFinal(realRoot)!);
        }

        string real = Directory.CreateDirectory(Path.Combine(under, "plreal", "pk")).FullName;
        _ = Directory.CreateSymbolicLink(Path.Combine(under, "pl"), Path.GetDirectoryName(real)!);
        return (Path.Combine(under, "pl", "pk"), PathHelper.ResolveFinal(real)!);
    }

    // The repository fixture: <root>/vt/w/repo with the working directory <repo>/sub, the run directory beside it, and the
    // swap target <home>/.config/repo/sub.
    private BuildRequest ArrangeRepositorySwap()
    {
        string work = Directory.CreateDirectory(Path.Combine(SwappableRepository, "sub")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(Home, ".config", "repo", "sub"));
        _ = Directory.CreateDirectory(RunDirectory);
        return Request(SwappableRepository, work);
    }

    // The run-directory fixture: the repository <root>/repo with the working directory <repo>/sub, the run directory
    // <root>/rp/w/run and the swap target <home>/.config/run.
    private BuildRequest ArrangeRunDirectorySwap(string? packagesRoot = null)
    {
        string repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string work = Directory.CreateDirectory(Path.Combine(repository, "sub")).FullName;
        _ = Directory.CreateDirectory(SwappableRunDirectory);
        _ = Directory.CreateDirectory(Path.Combine(Home, ".config", "run"));
        return Request(repository, work, packagesRoot);
    }

    // What the first sandbox's code does, done on the host: the directory moves aside and a link to $HOME/.config takes its
    // place.
    private void SwapForALinkToTheHomeConfig(string directory)
    {
        Directory.Move(directory, directory + ".moved");
        _ = Directory.CreateSymbolicLink(directory, Path.Combine(Home, ".config"));
    }

    // The recheck before a reused plan over the swappable run directory, asserted to refuse: the build retry's for
    // TheBuild, the next graph read's for TheNextGraphRead, the restore retry's otherwise (TheRestore, TheRetry).
    private BuildSandboxException RecheckRefuses(string recheck, BuildRequest request, RestoreHome home, BuildSandbox plan)
    {
        return Assert.Throws<BuildSandboxException>(() =>
        {
            if (recheck is TheBuild)
            {
                BuildSandboxPlan.RecheckBuildWorkingDirectory(request, SwappableRunDirectory, plan);
            }
            else if (recheck is TheNextGraphRead)
            {
                RestoreHomeBinds.RecheckBeforeNextGraphRead(request, SwappableRunDirectory, home, plan);
            }
            else
            {
                RestoreHomeBinds.RecheckBeforeRetry(request, SwappableRunDirectory, home, plan);
            }
        });
    }

    // The restore plan of `request` over `runDirectory` and `home`.
    private static BuildSandbox PlanRestore(BuildRequest request, string runDirectory, RestoreHome home) =>
        BuildSandboxPlan.ForRestore(request, runDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home);

    // The plan binds `bound` writable; then the first sandbox's code swaps its parent for a link to $HOME/.config.
    private void SwapTheParentOfABoundRoot(BuildSandbox plan, string bound)
    {
        Assert.Contains(bound, plan.WritablePaths, StringComparer.Ordinal);
        SwapForALinkToTheHomeConfig(Path.GetDirectoryName(bound)!);
    }

    // A request for the repository and working directory: the packages root outside $HOME (<root>/packages unless the row
    // names one), the run's own temp root.
    private BuildRequest Request(string repository, string workingDirectory, string? packagesRoot = null)
    {
        string dotnet = RealPackages.RealDotnet();
        return BuildRequestBuilder.Full(
            repository,
            dotnet,
            new TrustRoots(packagesRoot ?? Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName, Path.GetDirectoryName(dotnet) ?? dotnet, sdkVersion: null, repository),
            tempRoot: Directory.CreateDirectory(Path.Combine(_root, "tmproot")).FullName,
            workingDirectory: workingDirectory);
    }

    private static void AssertMentions(BuildSandboxException exception, params string[] fragments)
    {
        foreach (string fragment in fragments)
        {
            Assert.Contains(fragment, exception.Message, StringComparison.Ordinal);
        }
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
}
