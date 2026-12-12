using System.Runtime.Versioning;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1425, #1369 S3: the host packages root (<see cref="ToolPackages.HostRoot"/>, NuGet's fallback folder of sy11a-arch's restore
/// and load) is bound read-only by its real path in both tool sandboxes - in the load plan after the run's packages folder, and in
/// both plans before the tool directory, which both bind since #1369 S3-2 and which stays the last read-only bind - ALSO under <c>$HOME</c>: under a home folder the sandbox closes
/// with a tmpfs (<c>~/.cache</c>, #1473) its bind follows that tmpfs, and under a cold <c>~/.nuget</c> its mount point is created
/// inside the per-run throwaway. A missing root is created (0700, its missing parents too) and bound; an existing one under
/// <c>$HOME</c> is bound whatever its mode (outside it the #1426 trust check holds it, <c>ToolHostPackagesRootTrustTests</c>). A
/// root spelled through a link (one swapped in since <see cref="ToolPackages.ForRun"/> took its real path), one that is or
/// contains <c>$HOME</c>, one that is or contains a writable root of the plan, the file system root, a link cycle, a relative
/// or unclean spelling and a regular file are refused with the exact text. The plans no longer read <c>NUGET_PACKAGES</c>
/// themselves: the root comes in with the load's packages. On the base commit the root came from the variable and a root under
/// <c>$HOME</c> got no bind of its own. #1369 S3-1: both plans pin the root by its real path, read
/// without following a link at its name (<c>ToolSandboxPlan.PackagesPins</c>, <see cref="SandboxRootPin.TakeUnlinked"/>), so a
/// root moved away and replanted at its spelling, or swapped for a link to the moved original, fails the pin comparison
/// BuildProcess runs around every sandbox. Vacuity: both pin rows (<c>ThePlan_PinsTheHostRoot_AndAReplantedRootFailsThePin</c>,
/// <c>ThePlan_PinsTheHostRoot_AndALinkToTheMovedRootFailsThePin</c>) fail on the base commit 745ec6abb, where the plans pinned
/// only the run's packages folder. #1369 S3-2 changes no row's subject: the restore rows now expect the tool directory as the
/// last read-only bind (<c>WithRoot</c>). On the base, the S3-1 head fix/arch-run-packages (844daf240), that vacuity is compile
/// level only: the fixture passes the restore a tool directory its <c>Plan</c> does not take there.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolHostPackagesRootPlanTests : IDisposable
{
    private const string Tag = ", which the restore and load sandboxes read as NuGet's fallback folder,";

    private const string Reference = "(decision 0009, #1369, #1425)";

    private readonly ToolPlanFixture _fixture = new("sy11a-tool-host-packages-");

    public void Dispose() => _fixture.Dispose();

    // The plan of the given kind over the fixture's run folder and the host root `root`.
    private BuildSandbox PlanWith(string plan, string root, string? repository = null)
        => _fixture.Plan(plan, repository: repository, packages: _fixture.Packages with { HostRoot = root });

    // What each plan binds read-only with the host root `root`: in the load, after the run folder; in both, before the tool
    // directory, which both plans bind since #1369 S3-2.
    private string[] WithRoot(string plan, string root)
    {
        return plan is ToolPlanFixture.Restore
            ? [_fixture.Home, _fixture.Sdk, root, _fixture.Tool]
            : [_fixture.Home, _fixture.Sdk, _fixture.RunFolder, root, _fixture.Tool];
    }

    // An existing root: as it is outside $HOME, and group-writable under $HOME (there only a root the plan creates is held to a
    // mode). #1369 S3-1: outside $HOME an existing root is held to the #1426 trust check as well (ToolHostPackagesRootTrustTests);
    // the plain one passes it.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "plain outside home")]
    [InlineData(ToolPlanFixture.Load, "plain outside home")]
    [InlineData(ToolPlanFixture.Restore, "group-writable under home")]
    [InlineData(ToolPlanFixture.Load, "group-writable under home")]
    public void AnExistingRoot_IsBoundReadOnly_BeforeTheTool(string plan, string shape)
    {
        string root = _fixture.Folder(shape is "plain outside home" ? "host-packages" : Path.Combine("home", "host-packages"));
        if (shape is "group-writable under home")
        {
            File.SetUnixFileMode(root, File.GetUnixFileMode(root) | UnixFileMode.GroupWrite);
        }

        BuildSandbox sandbox = PlanWith(plan, root);

        Assert.Equal(WithRoot(plan, root), sandbox.ReadOnlyPaths);
        Assert.DoesNotContain(root, sandbox.WritablePaths, StringComparer.Ordinal);
    }

    // A missing root is created before the sandbox - owner-only, owned by the gate's account, its missing parents too - and bound
    // read-only, so a concurrent lint run that would create and fill it while the sandbox runs finds it closed.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "missing")]
    [InlineData(ToolPlanFixture.Load, "missing")]
    [InlineData(ToolPlanFixture.Restore, "missing parents")]
    [InlineData(ToolPlanFixture.Load, "missing parents")]
    public void AMissingRoot_IsCreatedOwnerOnly_AndBound(string plan, string shape)
    {
        string root = shape is "missing" ? Path.Combine(_fixture.Folder("out"), "nuget") : Path.Combine(_fixture.Root, "a", "b", "nuget");

        BuildSandbox sandbox = PlanWith(plan, root);

        Assert.Equal(WithRoot(plan, root), sandbox.ReadOnlyPaths);
        Assert.True(Directory.Exists(root), root);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(root));
        (uint owner, _) = Assert.NotNull(UnixStat.TryLStatOwnerAndMode(root));
        Assert.Equal(RootUserAdvisory.EffectiveUserId(), owner);
    }

    // #1369 S3: a root under a home folder the sandbox closes with a tmpfs (~/.cache, #1473) is bound back read-only: its
    // --ro-bind comes after the tmpfs over ~/.cache, so the sandbox sees the host's packages there and cannot write them. On the
    // base commit a root under $HOME got no bind at all, so behind the tmpfs it was invisible to the restore and the load.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ARootUnderTheClosedHomeCache_IsBoundBackReadOnlyAfterItsTmpfs(string plan)
    {
        string cache = Path.Combine(_fixture.Home, ".cache");
        string root = _fixture.Folder(Path.Combine("home", ".cache", "nuget-packages"));

        BuildSandbox sandbox = PlanWith(plan, root);

        Assert.Equal(WithRoot(plan, root), sandbox.ReadOnlyPaths);
        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, _fixture.Repository, _fixture.Dotnet, ["build"])];
        int tmpfs = Enumerable.Range(0, arguments.Count - 1).Single(at => arguments[at] is "--tmpfs" && arguments[at + 1] == cache);
        int bind = Enumerable.Range(0, arguments.Count - 2)
            .Single(at => arguments[at] is "--ro-bind" && arguments[at + 1] == root && arguments[at + 2] == root);
        Assert.InRange(tmpfs, 0, bind - 1);
    }

    // #1369 S3: the default root, ~/.nuget/packages, under a cold ~/.nuget (no NuGet.Config): bound read-only, and its mount
    // point is created inside the per-run ~/.nuget throwaway, so the bind lands on the host's packages. On the base commit the
    // root under $HOME got no bind, and the throwaway hid the host's packages from the sandbox.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ARootUnderAColdNuGetHome_IsBound_AndGetsItsMountPointInTheThrowaway(string plan)
    {
        string root = _fixture.Folder(Path.Combine("home", ".nuget", "packages"));
        string throwaway = Path.Combine(_fixture.Run, "restore-home", ".nuget");

        BuildSandbox sandbox = PlanWith(plan, root);

        Assert.Equal(WithRoot(plan, root), sandbox.ReadOnlyPaths);
        RestoreHome home = Assert.IsType<RestoreHome>(sandbox.RestoreHome);
        Assert.Contains(new ThrowawayBind(throwaway, Path.Combine(_fixture.Home, ".nuget")), home.ThrowawayBinds);
        Assert.True(Directory.Exists(Path.Combine(throwaway, "packages")), "the host root's mount point is missing in the ~/.nuget throwaway");
    }

    // A root the plan cannot bind read-only, with the exact refusal: the run folder the restore writes, a folder holding the
    // repository, $HOME and a folder holding it, the file system root, a link cycle, a spelling through a link, a relative and an
    // unclean spelling, and a regular file. The run folder is writable only in the restore.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "run folder")]
    [InlineData(ToolPlanFixture.Restore, "contains repository")]
    [InlineData(ToolPlanFixture.Load, "contains repository")]
    [InlineData(ToolPlanFixture.Restore, "home")]
    [InlineData(ToolPlanFixture.Load, "home")]
    [InlineData(ToolPlanFixture.Restore, "contains home")]
    [InlineData(ToolPlanFixture.Load, "contains home")]
    [InlineData(ToolPlanFixture.Restore, "root")]
    [InlineData(ToolPlanFixture.Load, "root")]
    [InlineData(ToolPlanFixture.Restore, "loop")]
    [InlineData(ToolPlanFixture.Load, "loop")]
    [InlineData(ToolPlanFixture.Restore, "link")]
    [InlineData(ToolPlanFixture.Load, "link")]
    [InlineData(ToolPlanFixture.Restore, "relative")]
    [InlineData(ToolPlanFixture.Load, "relative")]
    [InlineData(ToolPlanFixture.Restore, "dot-dot")]
    [InlineData(ToolPlanFixture.Load, "dot-dot")]
    [InlineData(ToolPlanFixture.Restore, "file")]
    [InlineData(ToolPlanFixture.Load, "file")]
    public void ARootThePlanCannotClose_IsRefusedWithTheExactText(string plan, string shape)
    {
        string repository = _fixture.Folder(Path.Combine("outer", "repo"));
        (string root, string expected) = Refusal(shape, ToolPlanFixture.Subject(plan), repository);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => PlanWith(plan, root, repository));

        Assert.Equal(expected, refusal.Message);
    }

    // #1369 S3-1: both plans pin the host root; moved away and a new directory made at its spelling, it fails the pin comparison.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ThePlan_PinsTheHostRoot_AndAReplantedRootFailsThePin(string plan)
    {
        (IReadOnlyList<SandboxRootPin> pins, string root, _) = PinAndMoveTheHostRoot(plan);
        _ = Directory.CreateDirectory(root);

        Assert.Equal(PinRefusalText(root), ToolPlanFixture.PinRefusal(pins).Message);
    }

    // #1369 S3-1: the pin reads the root without following a link at its name: moved away and a link to the moved original
    // left at its spelling - every followed identity unchanged - it still fails the pin comparison.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ThePlan_PinsTheHostRoot_AndALinkToTheMovedRootFailsThePin(string plan)
    {
        (IReadOnlyList<SandboxRootPin> pins, string root, string moved) = PinAndMoveTheHostRoot(plan);
        _ = Directory.CreateSymbolicLink(root, moved);

        Assert.Equal(PinRefusalText(root), ToolPlanFixture.PinRefusal(pins).Message);
    }

    // The plan's pins, which hold the fixture's host root (the plan creates it), after the root was moved away to `Moved`.
    private (IReadOnlyList<SandboxRootPin> Pins, string Root, string Moved) PinAndMoveTheHostRoot(string plan)
    {
        string root = _fixture.HostRoot;
        IReadOnlyList<SandboxRootPin> pins = ToolPlanFixture.PinsOf(PlanWith(plan, root), root);
        string moved = root + "-moved";
        Directory.Move(root, moved);
        return (pins, root, moved);
    }

    private static string PinRefusalText(string root)
        => $"the host's NuGet packages root {root} is no longer the directory the plan pinned ({SandboxRootPin.AfterExit}); sandboxed repository code moved it, or a directory above it, and planted another at that spelling, which the gate would read and bind; nothing of it is read or bound; keep the host's NuGet packages root in place while the tool runs (decision 0009, #1417)";

    // The host root of a refusal row and the plan's exact words for it, in `subject`'s words.
    private (string Root, string Expected) Refusal(string shape, string subject, string repository)
    {
        string fixedHome = $"; {subject} cannot bind it read-only without closing $HOME's throwaways {Reference}";
        return shape switch
        {
            "run folder" => (_fixture.RunFolder, Covers(_fixture.RunFolder, _fixture.RunFolder, subject)),
            "contains repository" => (Path.Combine(_fixture.Root, "outer"), Covers(Path.Combine(_fixture.Root, "outer"), repository, subject)),
            "home" => (_fixture.Home, $"the host packages root {_fixture.Home}{Tag} is $HOME ({_fixture.Home}) or contains it" + fixedHome),
            "contains home" => (_fixture.Root, $"the host packages root {_fixture.Root}{Tag} is $HOME ({_fixture.Home}) or contains it" + fixedHome),
            "root" => ("/", $"the host packages root /{Tag} is a file system root; {subject} cannot bind it read-only without closing the repository {Reference}"),
            "loop" => LoopRefusal(subject),
            "link" => LinkRefusal(subject),
            "relative" => ("nuget", Unclean("nuget", subject)),
            "dot-dot" => (Path.Combine(_fixture.Root, "out", "..", "nuget"), Unclean(Path.Combine(_fixture.Root, "out", "..", "nuget"), subject)),
            _ => FileRefusal(subject),
        };
    }

    private static string Covers(string root, string writable, string subject)
        => $"the host packages root {root}{Tag} is or contains {writable}, a root {subject} binds writable; a read-only bind would close it, and without one the sandbox could rewrite the host's packages; point NUGET_PACKAGES or globalPackagesFolder at a folder of its own {Reference}";

    private static string Unclean(string root, string subject)
        => $"the host packages root {root}{Tag} is not an absolute, clean path; {subject} cannot tell which folder to keep read-only; point NUGET_PACKAGES or globalPackagesFolder at a folder reached without links {Reference}";

    // A link cycle: the own-spelling check cannot resolve it.
    private (string Root, string Expected) LoopRefusal(string subject)
    {
        string loop = _fixture.Link("loop", Path.Combine(_fixture.Root, "loop"));
        return (loop, $"the host packages root{Tag} {loop} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {subject} binds it read-only and NuGet reads it by that path, so the gate cannot prove it is where its spelling says (decision 0009, #1404)");
    }

    // A spelling through a link: ForRun hands the real path, so a link here is one swapped in since.
    private (string Root, string Expected) LinkRefusal(string subject)
    {
        string real = _fixture.Folder("real-packages");
        string link = _fixture.Link("packages-link", real);
        return (link, $"the host packages root{Tag} {link} resolves to {real}, not to its own spelling; {subject} binds it read-only and NuGet reads it by that path, and code in an earlier sandbox may have swapped a part of it for a link, so the next use would reach what the link names; point NUGET_PACKAGES or globalPackagesFolder at a folder reached without links (decision 0009, #1404)");
    }

    private (string Root, string Expected) FileRefusal(string subject)
    {
        string file = Path.Combine(_fixture.Root, "nuget-file");
        File.WriteAllText(file, "not a folder");
        return (file, $"the host packages root {file}{Tag} is not a real directory; {subject} binds it read-only only when it is a directory of the gate's own account {Reference}");
    }
}
