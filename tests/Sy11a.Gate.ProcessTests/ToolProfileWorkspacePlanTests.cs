using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1447: the profile workspace of a <c>--workspace</c> run outside <c>$HOME</c> and the closed <c>/tmp</c>, under parents only
/// root may write (the host's own folder: a test cannot make one), is bound read-only by its real path in both tool sandboxes of
/// sy11a-arch; in both plans before the tool directory, which stays the last read-only bind. Its <c>--ro-bind</c> follows the
/// seed, every tmpfs mount and every writable bind in the argument list, so it wins. Both plans pin it by its spelling, under
/// <c>$HOME</c> too, where it gets no bind; a workspace replaced after the plan fails the pin. No workspace changes nothing. A
/// workspace that is or contains the repository or <c>$HOME</c>, one inside the repository, a linked spelling, one under a folder
/// the gate's account can write, a relative one and a file are refused before anything is created. #1369 S3-2 changes no row's
/// subject: the restore rows now expect the tool directory as the last read-only bind (<c>ReadOnly</c>). On the base, the S3-1
/// head fix/arch-run-packages (844daf240), that vacuity is compile level only: the fixture passes the restore a tool directory
/// its <c>Plan</c> does not take there.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolProfileWorkspacePlanTests : IDisposable
{
    private const string Workspace = "the profile workspace";

    private readonly ToolPlanFixture _fixture = new("sy11a-tool-workspace-");

    public void Dispose() => _fixture.Dispose();

    // What each plan binds read-only, with the workspace's bind `bound` (none when null): before the tool directory, which both
    // plans bind since #1369 S3-2.
    private string[] ReadOnly(string plan, string? bound)
    {
        string[] workspace = bound is null ? [] : [bound];
        ToolPackages packages = _fixture.Packages;
        return plan is ToolPlanFixture.Restore
            ? [_fixture.Home, _fixture.Sdk, packages.HostRoot, .. workspace, _fixture.Tool]
            : [_fixture.Home, _fixture.Sdk, packages.RunFolder, packages.HostRoot, .. workspace, _fixture.Tool];
    }

    private static List<SandboxRootPin> WorkspacePins(BuildSandbox sandbox) => [.. (sandbox.PinnedRoots ?? []).Where(pin => pin.What is Workspace)];

    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AWorkspaceWithRootOnlyParents_IsBoundReadOnlyAfterTheMounts_AndPinned(string plan)
    {
        string workspace = RootOnlyDirectory.Find();

        BuildSandbox sandbox = _fixture.Plan(plan, workspace: workspace);

        Assert.Equal(ReadOnly(plan, workspace), sandbox.ReadOnlyPaths);
        Assert.DoesNotContain(workspace, sandbox.WritablePaths, StringComparer.Ordinal);
        Assert.Equal(workspace, Assert.Single(WorkspacePins(sandbox)).Path);
        _ = ToolPlanFixture.PinsOf(sandbox, workspace);

        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, _fixture.Repository, _fixture.Dotnet, ["build"])];
        int bind = Enumerable.Range(0, arguments.Count - 2)
            .Single(start => arguments[start] is "--ro-bind" && arguments[start + 1] == workspace && arguments[start + 2] == workspace);
        Assert.InRange(arguments.IndexOf("--dev-bind"), 0, bind - 1);
        Assert.InRange(arguments.LastIndexOf("--tmpfs"), 0, bind - 1);
        Assert.InRange(arguments.LastIndexOf("--bind"), 0, bind - 1);
    }

    // Under $HOME the early read-only bind covers the workspace: no bind of its own, still pinned.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AWorkspaceUnderHome_IsNotBound_ButPinned(string plan)
    {
        string workspace = _fixture.Folder(Path.Combine("home", "ws"));

        BuildSandbox sandbox = _fixture.Plan(plan, workspace: workspace);

        Assert.Equal(ReadOnly(plan, bound: null), sandbox.ReadOnlyPaths);
        Assert.Equal(workspace, Assert.Single(WorkspacePins(sandbox)).Path);
    }

    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void NoWorkspace_AddsNeitherABindNorAPin(string plan)
    {
        BuildSandbox sandbox = _fixture.Plan(plan);

        Assert.Equal(ReadOnly(plan, bound: null), sandbox.ReadOnlyPaths);
        Assert.Empty(WorkspacePins(sandbox));
    }

    // A workspace under $HOME (the placement outside the tmpfs mounts that needs no root-only parents) renamed away after the
    // plan, with another planted at its spelling, fails the comparison after the sandbox, naming the spelling, before the host
    // reads or writes anything of it. (A repointed link cannot be planned: a linked spelling is refused.)
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AWorkspaceReplacedAfterThePlan_FailsThePin(string plan)
    {
        string spelling = _fixture.Folder(Path.Combine("home", "ws"));

        IReadOnlyList<SandboxRootPin> pins = ToolPlanFixture.PinsOf(_fixture.Plan(plan, workspace: spelling), spelling);

        Directory.Move(spelling, spelling + "-moved");
        _ = _fixture.Folder(Path.Combine("home", "ws"));
        Assert.Contains(spelling, ToolPlanFixture.PinRefusal(pins).Message, StringComparison.Ordinal);
    }

    // A workspace the plan cannot close; refused before the host packages root is created.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "repository", "a root the restore sandbox binds writable", "#1447")]
    [InlineData(ToolPlanFixture.Load, "repository", "a root the load sandbox binds writable", "#1447")]
    [InlineData(ToolPlanFixture.Restore, "contains repository", "a root the restore sandbox binds writable", "#1447")]
    [InlineData(ToolPlanFixture.Load, "contains repository", "a root the load sandbox binds writable", "#1447")]
    [InlineData(ToolPlanFixture.Restore, "inside repository", "lies inside a root the restore sandbox binds writable", "#1447")]
    [InlineData(ToolPlanFixture.Load, "inside repository", "lies inside a root the load sandbox binds writable", "#1447")]
    [InlineData(ToolPlanFixture.Restore, "link", "not to its own spelling; the restore sandbox binds it read-only", "#1404")]
    [InlineData(ToolPlanFixture.Load, "link", "not to its own spelling; the load sandbox binds it read-only", "#1404")]
    [InlineData(ToolPlanFixture.Restore, "writable parent", "a folder the gate's account can write", "#1447")]
    [InlineData(ToolPlanFixture.Load, "writable parent", "a folder the gate's account can write", "#1447")]
    [InlineData(ToolPlanFixture.Restore, "home", "is or contains the real $HOME", "#1447")]
    [InlineData(ToolPlanFixture.Load, "home", "is or contains the real $HOME", "#1447")]
    [InlineData(ToolPlanFixture.Restore, "relative", "is not a fully qualified path", "#1447")]
    [InlineData(ToolPlanFixture.Load, "relative", "is not a fully qualified path", "#1447")]
    [InlineData(ToolPlanFixture.Restore, "file", "is not a directory", "#1447")]
    [InlineData(ToolPlanFixture.Load, "file", "is not a directory", "#1447")]
    public void AWorkspaceThePlanCannotClose_IsRefused(string plan, string workspace, string expected, string reference)
    {
        string repository = _fixture.Folder(Path.Combine("outer", "repo"));
        string value = workspace switch
        {
            "repository" => repository,
            "contains repository" => Path.Combine(_fixture.Root, "outer"),
            "inside repository" => _fixture.Folder(Path.Combine("outer", "repo", "ws")),
            "link" => _fixture.Link("ws-link", _fixture.Folder(Path.Combine("home", "ws"))),
            "writable parent" => WritableParentWorkspace(),
            "home" => _fixture.Home,
            "relative" => "ws",
            _ => RegularFile(),
        };

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan, repository: repository, workspace: value));

        Assert.StartsWith($"{Workspace} {value} ", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(expected, refusal.Message, StringComparison.Ordinal);
        Assert.EndsWith($"(decision 0009, {reference})", refusal.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_fixture.HostRoot), "a refused plan created the host packages root");
    }

    // A workspace outside $HOME and the closed tmpfs mounts, under the fixture root the gate's account can write.
    private string WritableParentWorkspace()
    {
        Assert.SkipWhen(
            BuildSandboxArguments.TmpfsMounts.Any(mount => SandboxHomeGuards.EqualsOrUnder(_fixture.Root, mount)),
            $"{_fixture.Root} lies under a tmpfs the sandbox closes on this host, so the workspace there is not walked");
        return _fixture.Folder("ws");
    }

    private string RegularFile()
    {
        string file = Path.Combine(_fixture.Root, "ws-file");
        File.WriteAllText(file, "not a folder");
        return file;
    }
}
