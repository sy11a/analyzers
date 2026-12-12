using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1421, route 2: a read-only destination under a throwaway's destination is mounted on the spelling bwrap resolves inside
/// the throwaway (its source plus the destination's tail), a tree the restore wrote. Repository code renames a directory
/// between the source and the mount point away and puts a directory there whose last part is a relative link; the next
/// sandbox would land the read-only bind at the link's target. So no component below the source down to the mount point may
/// be a link: the restore plan, its recheck before the retry, and the build retry's recheck for the .nuget echo refuse one.
/// #1416, the covered case: the build plan and its retry recheck hold the throwaway root and the .nuget echo's source to their
/// own spelling. The homes are hand-built (the read-only path under test is the SDK root under a throwaway destination); the
/// swaps are done on the host, the way the earlier sandbox's code would. Fixture directories only; Linux only (real links).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ThrowawayMountPointLinkTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    private const string TheThrowawayRoot = "throwaway root";

    private const string TheEchoSource = "echo source";

    private const string AnUnsearchableComponent = "an unsearchable component";

    private const string ANameTooLong = "a name too long";

    private readonly string _root = PathHelper.ResolveFinal(Directory.CreateTempSubdirectory("sy11a-mountpoint-").FullName)!;

    // The fixture's $HOME, repository, run directory, the run's temp root and the throwaway root under it (all created).
    private readonly string _home;

    private readonly string _repository;

    private readonly string _runDirectory;

    private readonly string _tempRoot;

    private readonly string _throwawayRoot;

    // The directory the unreadable-component row locks, opened again before the fixture is deleted.
    private string? _locked;

    public ThrowawayMountPointLinkTests()
    {
        _home = Made("home");
        _repository = Made("repo");
        _runDirectory = Made("run");
        _tempRoot = Made("tmproot");
        _throwawayRoot = Made(Path.Combine("tmproot", "restore-home"));
    }

    public void Dispose()
    {
        if (_locked is { } locked)
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Directory.Delete(_root, recursive: true);
    }

    // The restore plan: the .dotnet throwaway's source holds a/b as a relative link to a/c, which holds the sdk the read-only
    // destination $HOME/.dotnet/a/b/sdk names. The plan refuses it, naming the mount point, its spelling in the throwaway and
    // the link.
    [Fact]
    public void TheRestorePlan_AMountPointThroughARelativeLinkInTheThrowaway_IsRefused()
    {
        RequireLinux();
        (ThrowawayBind bind, string sdk) = DotnetThrowaway();
        PlantRelativeLink(bind.Source);

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxPlan.ForRestore(Request(sdk), _runDirectory, Bubblewrap, AnyRestoreNetwork.Programs, new RestoreHome(_home, [bind])));

        AssertMountPointRefusal(refused, sdk, bind, "the restore sandbox");
    }

    // The restore's retry: the plan is made over a clean throwaway, the first attempt renames a away and plants the relative
    // link, and the recheck refuses the retry.
    [Fact]
    public void TheRestoreRetryRecheck_AMountPointSwappedForARelativeLink_IsRefused()
    {
        RequireLinux();
        (ThrowawayBind bind, string sdk) = DotnetThrowaway();
        RestoreHome home = new(_home, [bind]);
        BuildRequest request = Request(sdk);
        BuildSandbox plan = BuildSandboxPlan.ForRestore(request, _runDirectory, Bubblewrap, AnyRestoreNetwork.Programs, home);
        Assert.Contains(sdk, plan.ReadOnlyPaths, StringComparer.Ordinal);
        PlantRelativeLink(bind.Source);

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => RestoreHomeBinds.RecheckBeforeRetry(request, _runDirectory, home, plan));

        Assert.StartsWith("before the restore's retry: ", refused.Message, StringComparison.Ordinal);
        AssertMountPointRefusal(refused, sdk, bind, "the restore sandbox");
    }

    // The build retry: the build plan mounts the .nuget throwaway read-only at $HOME/.nuget (the echo), with the sdk under it.
    // After the first build a directory on the way to the mount point is a relative link: the recheck refuses.
    [Fact]
    public void TheBuildRetryRecheck_AMountPointInTheEchoSwappedForARelativeLink_IsRefused()
    {
        RequireLinux();
        (BuildRequest request, RestoreHome home, ThrowawayBind echo, string sdk) = CoveredHome();
        BuildSandbox plan = BuildSandboxPlan.For(request, _runDirectory, Bubblewrap, home);
        Assert.Equal([echo], plan.ReadOnlyThrowawayBinds);
        Assert.Contains(sdk, plan.ReadOnlyPaths, StringComparer.Ordinal);
        BuildSandboxPlan.RecheckBuildWorkingDirectory(request, _runDirectory, plan);
        PlantRelativeLink(echo.Source);

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.RecheckBuildWorkingDirectory(request, _runDirectory, plan));

        AssertMountPointRefusal(refused, sdk, echo, "the build sandbox");
    }

    // The build retry: after the first build the .nuget echo's source no longer holds the SDK root's mount point (moved away,
    // no link anywhere). The link walk passes a missing mount point, so the recheck holds the path to its seed too and refuses
    // it, naming the path and the throwaway, before bwrap would fail without naming it (97e8cd12a).
    [Fact]
    public void TheBuildRetryRecheck_AMountPointInTheEchoItsSeedNoLongerHolds_IsRefused()
    {
        RequireLinux();
        (BuildRequest request, RestoreHome home, ThrowawayBind echo, string sdk) = CoveredHome();
        BuildSandbox plan = BuildSandboxPlan.For(request, _runDirectory, Bubblewrap, home);
        Assert.Contains(sdk, plan.ReadOnlyPaths, StringComparer.Ordinal);
        BuildSandboxPlan.RecheckBuildWorkingDirectory(request, _runDirectory, plan);
        string a = Path.Combine(echo.Source, "a");
        Directory.Move(a, a + ".moved");

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.RecheckBuildWorkingDirectory(request, _runDirectory, plan));

        AssertMentions(
            refused,
            $"sandbox read-only path {sdk} is under the throwaway for {echo.Destination} but its seed did not materialize the path in {echo.Source}",
            "the build sandbox cannot mount it (decision 0009, #962)");
    }

    // A component between the throwaway's source and the mount point that cannot be read - under a directory the gate cannot
    // search (EACCES), or a name longer than the file system allows (ENAMETOOLONG) - is refused by the restore plan, fail
    // closed, naming where the walk stopped and the errno; nothing is bound.
    [Theory]
    [InlineData(AnUnsearchableComponent)]
    [InlineData(ANameTooLong)]
    public void TheRestorePlan_AMountPointComponentThatCannotBeRead_IsRefusedNamingTheErrno(string shape)
    {
        RequireLinux();
        (ThrowawayBind bind, string sdk) = DotnetThrowaway();
        string stopped;
        string errno;
        if (shape is AnUnsearchableComponent)
        {
            string locked = Path.Combine(bind.Source, "a");
            _locked = locked;
            File.SetUnixFileMode(locked, UnixFileMode.None);
            Assert.SkipWhen(Directory.Exists(Path.Combine(locked, "b")), "this account searches a directory of mode 000, so nothing is unreadable");
            stopped = Path.Combine(locked, "b");
            errno = "lstat failed with errno 13: Permission denied";
        }
        else
        {
            string tooLong = new('n', 300);
            sdk = Path.Combine(bind.Destination, tooLong, "sdk");
            stopped = Path.Combine(bind.Source, tooLong);
            errno = "lstat failed with errno 36: File name too long";
        }

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxPlan.ForRestore(Request(sdk), _runDirectory, Bubblewrap, AnyRestoreNetwork.Programs, new RestoreHome(_home, [bind])));

        AssertMentions(
            refused,
            $"the mount point of the read-only {sdk} in the throwaway for {bind.Destination} {Path.Combine(bind.Source, Path.GetRelativePath(bind.Destination, sdk))} cannot be inspected at {stopped} ({errno})",
            "the restore sandbox mounts",
            "nothing is bound (decision 0009, #1421)");
    }

    // The control: the throwaway's own destination as the read-only path has no component below the source to judge, and a
    // link-free tree passes the plan and every recheck.
    [Fact]
    public void ALinkFreeMountPointAndTheDestinationItself_AreNotRefused()
    {
        RequireLinux();
        (ThrowawayBind bind, string sdk) = DotnetThrowaway();
        RestoreHome home = new(_home, [bind]);

        BuildSandbox atDestination = BuildSandboxPlan.ForRestore(Request(bind.Destination), _runDirectory, Bubblewrap, AnyRestoreNetwork.Programs, home);
        BuildSandbox below = BuildSandboxPlan.ForRestore(Request(sdk), _runDirectory, Bubblewrap, AnyRestoreNetwork.Programs, home);
        RestoreHomeBinds.RecheckBeforeRetry(Request(sdk), _runDirectory, home, below);

        Assert.Contains(bind.Destination, atDestination.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.Contains(sdk, below.ReadOnlyPaths, StringComparer.Ordinal);
    }

    // #1416, the covered case: the throwaway root, or the .nuget echo's source, spelled through a link is refused by the
    // build plan; swapped for a link after the plan was made over the real tree (by the first build), it is refused by the
    // build retry's recheck. Each refusal names the real path and the TMPDIR remedy.
    [Theory]
    [InlineData(TheThrowawayRoot, false)]
    [InlineData(TheEchoSource, false)]
    [InlineData(TheThrowawayRoot, true)]
    [InlineData(TheEchoSource, true)]
    public void TheBuildPlanAndItsRetryRecheck_ALinkedThrowawayRootOrEchoSource_IsRefused(string linked, bool afterThePlan)
    {
        RequireLinux();
        (BuildRequest request, RestoreHome home, ThrowawayBind echo, _) = CoveredHome();
        BuildSandbox? plan = afterThePlan ? BuildSandboxPlan.For(request, _runDirectory, Bubblewrap, home) : null;
        (string spelled, string what) = linked is TheThrowawayRoot
            ? (_throwawayRoot, "the restore's throwaway root")
            : (echo.Source, $"the packages throwaway for {echo.Destination}");
        string real = SwapForALinkToACopy(spelled);

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() =>
        {
            if (plan is null)
            {
                _ = BuildSandboxPlan.For(request, _runDirectory, Bubblewrap, home);
                return;
            }

            BuildSandboxPlan.RecheckBuildWorkingDirectory(request, _runDirectory, plan);
        });

        AssertMentions(
            refused,
            $"{what} {spelled} resolves to {real}, not to its own spelling",
            "the build sandbox binds it read-only by that spelling in every sandbox of the plan, and the gate trusts what the closure check verified there",
            "set TMPDIR to a directory the sandbox closes, under /tmp or the read-only $HOME (#1416)");
    }

    // The .dotnet throwaway (source <tempRoot>/restore-home/.dotnet, destination $HOME/.dotnet) whose seed holds a/b/sdk.
    private (ThrowawayBind Bind, string Sdk) DotnetThrowaway()
    {
        string source = Path.Combine(_throwawayRoot, ".dotnet");
        _ = Directory.CreateDirectory(Path.Combine(source, "a", "b", "sdk"));
        ThrowawayBind bind = new(source, Path.Combine(_home, ".dotnet"));
        return (bind, Path.Combine(bind.Destination, "a", "b", "sdk"));
    }

    // The covered case: the .nuget throwaway covers the packages root $HOME/.nuget/packages and is the build's echo; the SDK
    // root $HOME/.nuget/a/b/sdk lies under it, seeded in the source.
    private (BuildRequest Request, RestoreHome Home, ThrowawayBind Echo, string Sdk) CoveredHome()
    {
        string source = Path.Combine(_throwawayRoot, ".nuget");
        _ = Directory.CreateDirectory(Path.Combine(source, "packages"));
        _ = Directory.CreateDirectory(Path.Combine(source, "a", "b", "sdk"));
        ThrowawayBind echo = new(source, Path.Combine(_home, ".nuget"));
        string sdk = Path.Combine(echo.Destination, "a", "b", "sdk");
        BuildRequest request = Request(sdk, packagesRoot: Path.Combine(echo.Destination, "packages"));
        return (request, new RestoreHome(_home, [echo], PackagesThrowaway: echo, ThrowawayRoot: _throwawayRoot), echo, sdk);
    }

    // What the earlier sandbox's code does inside the throwaway: <source>/a moves away, and a new <source>/a holds c/sdk and b,
    // a relative link to c.
    private static void PlantRelativeLink(string source)
    {
        string a = Path.Combine(source, "a");
        Directory.Move(a, a + ".moved");
        _ = Directory.CreateDirectory(Path.Combine(a, "c", "sdk"));
        _ = Directory.CreateSymbolicLink(Path.Combine(a, "b"), "c");
    }

    // The directory is copied (empty) beside itself, moved away, and a link to the copy takes its place. Returns the real path
    // the spelling now resolves to.
    private static string SwapForALinkToACopy(string directory)
    {
        string copy = directory + ".copy";
        foreach (string sub in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories))
        {
            _ = Directory.CreateDirectory(Path.Combine(copy, Path.GetRelativePath(directory, sub)));
        }

        _ = Directory.CreateDirectory(copy);
        Directory.Move(directory, directory + ".moved");
        _ = Directory.CreateSymbolicLink(directory, copy);
        return PathHelper.ResolveFinal(copy)!;
    }

    private string Made(string relative) => Directory.CreateDirectory(Path.Combine(_root, relative)).FullName;

    private BuildRequest Request(string netCoreRoot, string? packagesRoot = null)
    {
        return BuildRequestBuilder.Full(
            _repository,
            Path.Combine(netCoreRoot, "dotnet"),
            new TrustRoots(packagesRoot ?? Path.Combine(_home, ".nuget", "packages"), netCoreRoot, sdkVersion: null, _repository),
            tempRoot: _tempRoot,
            selfPolicy: true);
    }

    private static void AssertMountPointRefusal(BuildSandboxException refused, string path, ThrowawayBind bind, string sandbox)
    {
        string inThrowaway = Path.Combine(bind.Source, "a", "b", "sdk");
        AssertMentions(
            refused,
            $"the mount point of the read-only {path} in the throwaway for {bind.Destination} {inThrowaway} passes through the link {Path.Combine(bind.Source, "a", "b")}",
            $"{sandbox} mounts {path} read-only on that spelling, which the restore could write, and bwrap would follow a link there to its target",
            "so the read-only bind would land where the link names",
            "one there was planted by repository code an earlier sandbox ran (#1421) (decision 0009, #1421)");
    }

    private static void AssertMentions(BuildSandboxException exception, params string[] fragments) => Assert.All(fragments, fragment => Assert.Contains(fragment, exception.Message, StringComparison.Ordinal));

    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
}
