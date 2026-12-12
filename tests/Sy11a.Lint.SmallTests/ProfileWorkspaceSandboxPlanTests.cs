using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.ProcessTests;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1447 in the lint's plans: the profile workspace of a request (<see cref="BuildRequest.Workspace"/>) outside the read-only
/// $HOME and the closed /tmp, under parents only root may write (the host's own folder), is bound read-only by the build plan,
/// the restore plan and the graph read's list under the restore (<see cref="BuildSandboxPlan.RestoreReadOnlyPaths"/>); its
/// --ro-bind comes after the seed, the tmpfs mounts and every writable bind, so it wins. Both plans pin it by its spelling,
/// under the $HOME too, where it gets no bind. No workspace adds neither. A workspace that is the repository or the $HOME, one
/// inside the repository, a linked spelling and one under a folder the gate's account can write are refused in the plan's own
/// words before the plan is made. Fixture directories and the host's root-only folder; the plans are Linux's.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ProfileWorkspaceSandboxPlanTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    private const string TheBuild = "build";

    private const string TheRestore = "restore";

    private const string Workspace = "the profile workspace";

    private readonly string _root = ResolvedPath.Of(Directory.CreateTempSubdirectory("sy11a-workspace-plan-").FullName);

    // The fixture's folders, each created under the root when first named.
    private string Home => FolderOf("home");

    private string Repository => FolderOf("repo");

    private string RunDirectory => FolderOf("run");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string FolderOf(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    // A --self-policy request (no tool directory bind) whose SDK and packages root lie under the read-only fixture home, with
    // the given workspace.
    private BuildRequest RequestWith(string? workspace)
    {
        string sdk = FolderOf("home", ".dotnet");
        BuildRequest request = BuildRequestBuilder.Full(
            Repository,
            Path.Combine(sdk, "dotnet"),
            new TrustRoots(FolderOf("home", ".nuget", "packages"), sdk, sdkVersion: null, Repository),
            tempRoot: FolderOf("tmproot"),
            selfPolicy: true);
        return request with { Workspace = workspace };
    }

    private BuildSandbox PlanOf(string plan, string? workspace)
    {
        BuildRequest request = RequestWith(workspace);
        RestoreHome home = new(Home, []);
        return plan is TheBuild
            ? BuildSandboxPlan.For(request, RunDirectory, Bubblewrap, home)
            : BuildSandboxPlan.ForRestore(request, RunDirectory, Bubblewrap, AnyRestoreNetwork.Programs, home);
    }

    private static List<SandboxRootPin> WorkspacePins(BuildSandbox sandbox) => [.. (sandbox.PinnedRoots ?? []).Where(pin => pin.What is Workspace)];

    // Bound read-only and pinned by both plans; in the bwrap arguments its --ro-bind follows the seed, every tmpfs mount and
    // every writable bind, so nothing mounted earlier uncovers it.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void AWorkspaceWithRootOnlyParents_IsBoundReadOnlyAfterTheMounts_AndPinned(string plan)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        string workspace = RootOnlyDirectory.Find();

        BuildSandbox sandbox = PlanOf(plan, workspace);

        Assert.Contains(workspace, sandbox.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.DoesNotContain(workspace, sandbox.WritablePaths, StringComparer.Ordinal);
        SandboxRootPin pin = Assert.Single(WorkspacePins(sandbox));
        Assert.Equal(workspace, pin.Path);

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(sandbox, Repository, Path.Combine(Home, ".dotnet", "dotnet"), [plan]);
        int bind = Enumerable.Range(0, arguments.Count - 2)
            .Single(start => arguments[start] is "--ro-bind" && arguments[start + 1] == workspace && arguments[start + 2] == workspace);
        int[] mounts = [.. Enumerable.Range(0, bind).Where(index => arguments[index] is "--dev-bind" or "--tmpfs" or "--bind")];
        Assert.NotEmpty(mounts);
        Assert.Contains(mounts, index => arguments[index] is "--tmpfs" && arguments[index + 1] == BuildSandboxArguments.TmpfsMounts[0]);
        Assert.DoesNotContain(Enumerable.Range(bind, arguments.Count - bind), index => arguments[index] is "--dev-bind" or "--tmpfs" or "--bind");
    }

    // The graph read runs under the restore's read-only list: the workspace is on it.
    [Fact]
    public void TheRestoreReadOnlyPaths_HoldTheWorkspace()
    {
        string workspace = RootOnlyDirectory.Find();

        IReadOnlyList<string> paths = BuildSandboxPlan.RestoreReadOnlyPaths(RequestWith(workspace), RunDirectory, new RestoreHome(Home, []));

        Assert.Contains(workspace, paths, StringComparer.Ordinal);
    }

    // Under the read-only $HOME the workspace needs no bind of its own, and is still pinned by its spelling.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void AWorkspaceUnderTheHome_IsNotBound_ButPinned(string plan)
    {
        string workspace = FolderOf("home", "ws");

        BuildSandbox sandbox = PlanOf(plan, workspace);

        Assert.DoesNotContain(workspace, sandbox.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.Equal(workspace, Assert.Single(WorkspacePins(sandbox)).Path);
    }

    // Outside profile mode the plans neither bind nor pin a workspace.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void NoWorkspace_AddsNeitherABindNorAPin(string plan)
    {
        string unused = FolderOf("repo", "ws");

        BuildSandbox sandbox = PlanOf(plan, workspace: null);

        Assert.DoesNotContain(unused, sandbox.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.Empty(WorkspacePins(sandbox));
    }

    // A workspace the plan cannot close: the repository (a writable root of both plans), the $HOME, a folder inside the
    // repository, a spelling through a link, and a folder outside the $HOME under the fixture root, which the gate's account can
    // write.
    [Theory]
    [InlineData(TheBuild, "the repository", "is or contains ", "a root the build sandbox binds writable")]
    [InlineData(TheRestore, "the repository", "is or contains ", "a root the restore sandbox binds writable")]
    [InlineData(TheBuild, "the home", "is or contains ", "is or contains the real $HOME")]
    [InlineData(TheRestore, "the home", "is or contains ", "is or contains the real $HOME")]
    [InlineData(TheBuild, "inside the repository", "lies inside ", "lies inside a root the build sandbox binds writable")]
    [InlineData(TheRestore, "inside the repository", "lies inside ", "lies inside a root the restore sandbox binds writable")]
    [InlineData(TheBuild, "a link", "resolves to ", "not to its own spelling; the build sandbox binds it read-only")]
    [InlineData(TheRestore, "a link", "resolves to ", "not to its own spelling; the restore sandbox binds it read-only")]
    [InlineData(TheBuild, "a writable parent", "lies under ", "a folder the gate's account can write")]
    [InlineData(TheRestore, "a writable parent", "lies under ", "a folder the gate's account can write")]
    public void AWorkspaceThePlanCannotClose_IsRefused(string plan, string workspace, string verb, string expected)
    {
        string path = workspace switch
        {
            "the repository" => Repository,
            "the home" => Home,
            "inside the repository" => FolderOf("repo", "ws"),
            "a link" => File.CreateSymbolicLink(Path.Combine(_root, "ws-link"), FolderOf("home", "ws")).FullName,
            _ => WritableParentWorkspace(),
        };

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => PlanOf(plan, path));

        Assert.StartsWith($"{Workspace} {path} {verb}", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(expected, refusal.Message, StringComparison.Ordinal);
    }

    // A workspace outside the $HOME and the closed tmpfs mounts, under the fixture root the gate's account can write.
    private string WritableParentWorkspace()
    {
        Assert.SkipWhen(
            BuildSandboxArguments.TmpfsMounts.Any(mount => BuildSandboxPlan.PathEqualsOrUnder(_root, mount)),
            $"{_root} lies under a tmpfs the sandbox closes on this host, so the workspace there is not walked");
        return FolderOf("ws");
    }
}
