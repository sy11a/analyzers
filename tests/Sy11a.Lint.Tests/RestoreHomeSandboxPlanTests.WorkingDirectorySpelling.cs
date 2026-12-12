using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1396, the plan side of the fix: inside every writable root of the plan that contains the build working directory (the
/// repository, the run directory, the run's temp root, the restore's packages root outside $HOME and its kept writable home
/// roots) no component below the root may be a link, and the working directory must resolve where its spelling says; a
/// spelling that cannot be resolved is refused, and so is a packages root or working directory that is not fully qualified.
/// The checks run in both plans, in the restore's retry recheck (RestoreHomeBinds.RecheckBeforeRetry) and in the build's
/// retry recheck (BuildSandboxPlan.RecheckBuildWorkingDirectory, called by BuildRetry after the run directory's reset).
/// </summary>
public sealed partial class RestoreHomeSandboxPlanTests
{
    // The writable roots a swapped working directory can lie in, beside the repository (InTheRepository).
    private const string InTheTempRoot = "temp-root";

    private const string InAKeptHomeRoot = "kept-home-root";

    // The first attempt's code renames a directory below the root and leaves a relative link back to it, inside the same
    // root: the working directory still resolves to its own content, but through a link the next sandbox would follow. The
    // restore plan made before the swap stands (the control half); after it the retry recheck and a new restore plan refuse,
    // naming the link and the root - and the build plan too, except for a kept home root, which the build does not bind.
    [Theory]
    [InlineData(InTheRepository, "the repository")]
    [InlineData(InTheTempRoot, "the run's temp root")]
    [InlineData(InAKeptHomeRoot, "a configured writable root under $HOME")]
    public void AWorkingDirectoryParentSwappedForALinkBackIntoItsRoot_IsRefusedBeforeTheNextSandbox(string container, string what)
    {
        RequireLinux();
        (BuildRequest request, RestoreHome home, string work, string link) = ArrangeInsideARoot(container);
        BuildSandbox plan = PlanRestore(request, home);
        SwapForALinkBack(link);
        string passesThrough = $"passes through the link {link} inside {what}";

        BuildSandboxException retry = Assert.Throws<BuildSandboxException>(() => RestoreHomeBinds.RecheckBeforeRetry(request, _runDirectory, home, plan));
        BuildSandboxException restore = RefuseRestore(request, home);

        AssertMentions(retry, "before the restore's retry", work, passesThrough, "the restore sandbox", "#1396");
        AssertMentions(restore, work, passesThrough, "the restore sandbox", "#1396");
        if (container is InAKeptHomeRoot)
        {
            return;
        }

        AssertMentions(RefuseBuild(request, home), work, passesThrough, "the build sandbox", "#1396");
    }

    // The build's retry (BuildRetry) reuses the build plan after the first build ran repository code: the working directory's
    // parent swapped for a link into $HOME during that build is refused before the second attempt. The plan made before the
    // swap stands, so the refusal is the recheck's.
    [Fact]
    public void TheBuildRetryRecheck_AfterTheWorkingDirectoryParentWasSwappedForALinkIntoTheHome_Refuses()
    {
        RequireLinux();
        (BuildRequest request, string work, _) = ArrangeSwap(InTheRepository);
        BuildSandbox plan = PlanBuild(request, new RestoreHome(_home, []));
        SwapOnTheHost(work);

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.RecheckBuildWorkingDirectory(request, _runDirectory, plan));

        AssertMentions(exception, work, $"passes through the link {Path.GetDirectoryName(work)} inside the repository", "the build sandbox", "#1396");
    }

    // The #1023 rule in the restore's retry recheck: a working directory outside every writable root (it keeps a bind of its
    // own, by its spelling) whose parent was re-pointed into the real $HOME between the attempts is refused.
    [Fact]
    public void TheRetryRecheck_AWorkingDirectoryOutsideTheRepositoryRepointedIntoTheHome_IsRefused()
    {
        RequireLinux();
        string work = Directory.CreateDirectory(Path.Combine(_root, "outside", "a", "b")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(_home, ".config", "b"));
        BuildRequest request = SpellingRequest(work);
        RestoreHome home = new(_home, []);
        BuildSandbox plan = PlanRestore(request, home);
        SwapOnTheHost(work);

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => RestoreHomeBinds.RecheckBeforeRetry(request, _runDirectory, home, plan));

        AssertMentions(exception, "before the restore's retry", work, "lies under $HOME", "the restore sandbox", "#1023");
    }

    // A working directory below a link cycle inside the repository cannot be resolved: both plans without a prepared $HOME
    // (whose #1043 guards would meet it first) and the build's retry recheck refuse it, naming it, at the first link of the
    // cycle.
    [Fact]
    public void AWorkingDirectoryBelowALinkCycleInsideTheRepository_IsRefused()
    {
        RequireLinux();
        string loop = Path.Combine(_repository, "loop");
        _ = Directory.CreateSymbolicLink(loop, "loop");
        string work = Path.Combine(loop, "sub");
        BuildRequest request = SpellingRequest(work);

        BuildSandboxException build = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.For(request, _runDirectory, AnyBubblewrap, home: null));
        BuildSandboxException restore = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.ForRestore(request, _runDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home: null));
        BuildSandboxException retry = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.RecheckBuildWorkingDirectory(request, _runDirectory));

        AssertMentions(build, work, $"passes through the link {loop}", "the build sandbox", "#1396");
        AssertMentions(restore, work, $"passes through the link {loop}", "the restore sandbox", "#1396");
        AssertMentions(retry, work, $"passes through the link {loop}", "the build sandbox", "#1396");
    }

    // A packages root or working directory that is not fully qualified would be resolved by bwrap against its own working
    // directory: the build plan, the restore plan and the restore's retry recheck refuse it, naming it.
    [Theory]
    [InlineData("the packages root", "build")]
    [InlineData("the packages root", "restore")]
    [InlineData("the packages root", "retry")]
    [InlineData("the build working directory", "build")]
    [InlineData("the build working directory", "restore")]
    [InlineData("the build working directory", "retry")]
    public void ARelativePackagesRootOrWorkingDirectory_IsRefused(string what, string plan)
    {
        RequireLinux();
        string relative = Path.Combine("relative", "path");
        BuildRequest request = what is "the packages root"
            ? SpellingRequest(_workDirectory, packagesRoot: relative)
            : SpellingRequest(relative);
        RestoreHome home = new(_home, []);

        // The retry rows: no restore plan can be made over a relative spelling, so the recheck gets an empty one (#1506: the
        // plan is required); it refuses the spelling before it judges the plan's gate folders.
        BuildSandboxException exception = plan switch
        {
            "build" => RefuseBuild(request, home),
            "restore" => RefuseRestore(request, home),
            _ => Assert.Throws<BuildSandboxException>(() => RestoreHomeBinds.RecheckBeforeRetry(request, _runDirectory, home, new BuildSandbox([], [], AnyBubblewrap))),
        };

        AssertMentions(exception, $"{what} {relative} is not a fully qualified path", plan is "build" ? "the build sandbox" : "the restore sandbox", "#1396");
    }

    // The fixture of the swap rows: the working directory <root>/a/b (for the kept home root, the repository lies at
    // <root>/x/repo and the working directory inside it, so the link sits above the repository and below the root), the
    // request and the $HOME plan, and the directory the swap replaces by a link.
    private (BuildRequest Request, RestoreHome Home, string Work, string Link) ArrangeInsideARoot(string container)
    {
        if (container is InAKeptHomeRoot)
        {
            string kept = Directory.CreateDirectory(Path.Combine(_home, ".local", "share", "kept")).FullName;
            string repository = Directory.CreateDirectory(Path.Combine(kept, "x", "repo")).FullName;
            string inRepository = Directory.CreateDirectory(Path.Combine(repository, "a", "b")).FullName;
            return (SpellingRequest(inRepository, repository: repository), new RestoreHome(_home, [], WritableHomeRoots: [kept]), inRepository, Path.Combine(kept, "x"));
        }

        string root = container is InTheTempRoot ? TempRootOfTheRun() : _repository;
        string work = Directory.CreateDirectory(Path.Combine(root, "a", "b")).FullName;
        return (SpellingRequest(work), new RestoreHome(_home, []), work, Path.Combine(root, "a"));
    }

    // What the first attempt's code does: the directory moves aside and a relative link back to it takes its place.
    private static void SwapForALinkBack(string directory)
    {
        Directory.Move(directory, directory + ".moved");
        _ = Directory.CreateSymbolicLink(directory, Path.GetFileName(directory) + ".moved");
    }

    // The run's temp root of the spelling rows: its own directory beside the repository, the run directory and $HOME.
    private string TempRootOfTheRun() => Directory.CreateDirectory(Path.Combine(_root, "tmproot")).FullName;

    // A request for the working directory: the packages root outside $HOME (made, unless given), the run's own temp root.
    private BuildRequest SpellingRequest(string workingDirectory, string? packagesRoot = null, string? repository = null)
    {
        string repo = repository ?? _repository;
        string dotnet = RealPackages.RealDotnet();
        return BuildRequestBuilder.Full(
            repo,
            dotnet,
            new TrustRoots(packagesRoot ?? Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName, Path.GetDirectoryName(dotnet) ?? dotnet, sdkVersion: null, repo),
            tempRoot: TempRootOfTheRun(),
            workingDirectory: workingDirectory);
    }
}
