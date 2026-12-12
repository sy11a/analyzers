using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1447, the profile workspace's decision (<see cref="ProfileWorkspaceBind.Close"/>), driven through its seam with a given
/// workspace, $HOME and writable roots: no workspace closes nothing; a workspace outside the $HOME and the closed /tmp and
/// /run/user is bound read-only when only root may write its parents, and refused, naming the folder, when the gate's account
/// can write one; one under the $HOME or a closed tmpfs gets no bind. Every closed workspace is pinned by its spelling, and a
/// spelling that names another directory after the plan fails the pin. A linked spelling, a path that is not fully qualified,
/// cannot be resolved, is a file system root or not a directory, a workspace that is or contains the $HOME, one inside a
/// writable root and one that is or contains a writable root (by its real path or by its spelling) are refused. Fixture
/// directories and the host's own root-only folder; the decision is Linux's.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ProfileWorkspaceBindCloseTests : IDisposable
{
    private const string Subject = "the test sandbox";

    private const string What = "the profile workspace";

    private readonly string _root = ResolvedPath.Of(Directory.CreateTempSubdirectory("sy11a-profile-workspace-").FullName);

    // A fixture directory under the closed /tmp itself, whatever TMPDIR names; created by the rows that need it.
    private readonly string _tmpRoot = Path.Combine("/tmp", "sy11a-profile-workspace-" + Guid.NewGuid().ToString("N"));

    public ProfileWorkspaceBindCloseTests() => _ = Directory.CreateDirectory(Home);

    private string Home => Path.Combine(_root, "home");

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        if (!Directory.Exists(_tmpRoot))
        {
            return;
        }

        Directory.Delete(_tmpRoot, recursive: true);
    }

    private string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    private ToolClosedPaths Close(string? workspace, params string[] writable) =>
        ProfileWorkspaceBind.Close(workspace, Home, writable, Subject);

    // The decision is refused; answers the refusal's message, which names the workspace and #1447.
    private string Refusal(string workspace, params string[] writable)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Close(workspace, writable));
        Assert.StartsWith(What + " ", refusal.Message, StringComparison.Ordinal);
        Assert.EndsWith("(decision 0009, #1447)", refusal.Message, StringComparison.Ordinal);
        return refusal.Message;
    }

    // The one pin of a closed workspace: its spelling, the identity of the directory that spelling names now, and #1447.
    private static void AssertPinnedBySpelling(ToolClosedPaths closed, string spelling)
    {
        SandboxRootPin pin = Assert.Single(closed.Pins);
        SandboxRootPin expected = SandboxRootPin.Take(spelling, What, "any");
        Assert.Equal((spelling, What, expected.Device, expected.Inode), (pin.Path, pin.What, pin.Device, pin.Inode));
        Assert.Contains("#1447", pin.Remedy, StringComparison.Ordinal);
    }

    private static void SkipUnlessOutsideTmpfs(string path)
    {
        Assert.SkipWhen(
            BuildSandboxArguments.TmpfsMounts.Any(mount => SandboxHomeGuards.EqualsOrUnder(path, mount)),
            $"{path} lies under a tmpfs the sandbox closes on this host, so no plan binds it");
    }

    [Fact]
    public void NoWritableList_IsAnArgumentError() =>
        _ = Assert.Throws<ArgumentNullException>(() => ProfileWorkspaceBind.Close(Folder("ws"), Home, null!, Subject));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ABlankSubject_IsAnArgumentError(string subject) =>
        _ = Assert.ThrowsAny<ArgumentException>(() => ProfileWorkspaceBind.Close(Folder("ws"), Home, [], subject));

    // Outside profile mode there is no workspace: nothing bound, nothing pinned.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoWorkspace_ClosesNothing(string? workspace)
    {
        ToolClosedPaths closed = Close(workspace);

        Assert.Empty(closed.ReadOnly);
        Assert.Empty(closed.Pins);
    }

    // Outside the $HOME and the closed tmpfs mounts, under parents only root may write (the host's own folder: a test cannot make
    // one): bound read-only by its real path, pinned by its spelling. The same with no $HOME in the plan.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWorkspaceOutsideTheHomeWithRootOnlyParents_IsBoundReadOnly_AndPinned(bool withHome)
    {
        string workspace = RootOnlyDirectory.Find();

        ToolClosedPaths closed = ProfileWorkspaceBind.Close(workspace, withHome ? Home : null, [Folder("repo")], Subject);

        Assert.Equal(workspace, Assert.Single(closed.ReadOnly));
        AssertPinnedBySpelling(closed, workspace);
    }

    // Outside the $HOME and the closed tmpfs mounts under a folder the gate's account can write (the fixture's): refused,
    // naming that folder - the sandbox could rename it and plant another workspace at the spelling for the next run. With no
    // $HOME in the plan the fixture home is no cover either. The named folder is the fixture root or one above it.
    [Theory]
    [InlineData("outside the home", true)]
    [InlineData("in the fixture home, no home in the plan", false)]
    public void AWorkspaceUnderAWritableParentOutsideTheHome_IsRefused_NamingTheParent(string placement, bool withHome)
    {
        SkipUnlessOutsideTmpfs(_root);
        string workspace = withHome ? Folder("ws") : Folder("home", "ws");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ProfileWorkspaceBind.Close(workspace, withHome ? Home : null, [], Subject));

        string message = refusal.Message;
        string opening = $"{What} {workspace} lies under ";
        Assert.StartsWith(opening, message, StringComparison.Ordinal);
        string parent = message[opening.Length..message.IndexOf(", a folder the gate's account can write or make writable; ", StringComparison.Ordinal)];
        Assert.True(SandboxHomeGuards.EqualsOrUnder(_root, parent), $"{placement}: {parent} is not the fixture root or above it");
        Assert.Contains("keep the workspace under $HOME, or in a folder whose parents only root may write", message, StringComparison.Ordinal);
        Assert.EndsWith("(decision 0009, #1447)", message, StringComparison.Ordinal);
    }

    // A spelling that passes through a link - the workspace itself a link, a link on a folder above it, or a link outside the
    // $HOME to a workspace under it - is refused before anything is pinned: a run could repoint the link, and the next run
    // would bind and pin what it names.
    [Theory]
    [InlineData("the workspace")]
    [InlineData("a folder above it")]
    [InlineData("to a workspace under the home")]
    public void AWorkspaceSpelledThroughALink_IsRefused(string link)
    {
        string real = link is "to a workspace under the home" ? Folder("home", "ws") : Folder("outer", "ws");
        string spelling = link is "a folder above it"
            ? Path.Combine(File.CreateSymbolicLink(Path.Combine(_root, "outer-link"), Path.Combine(_root, "outer")).FullName, "ws")
            : File.CreateSymbolicLink(Path.Combine(_root, "ws-link"), real).FullName;

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Close(spelling));

        Assert.StartsWith($"{What} {spelling} resolves to {real}, not to its own spelling; {Subject} binds it read-only by its real path", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("pass --workspace as the workspace's real path, reached without links (#1447)", refusal.Message, StringComparison.Ordinal);
    }

    // Under the read-only $HOME and inside no writable root: no bind, but pinned.
    [Fact]
    public void AWorkspaceUnderTheHome_IsNotBound_ButPinned()
    {
        string workspace = Folder("home", "ws");

        ToolClosedPaths closed = Close(workspace, Folder("repo"));

        Assert.Empty(closed.ReadOnly);
        AssertPinnedBySpelling(closed, workspace);
    }

    // Inside a writable root of the plan - under the $HOME, under /tmp, or outside both - the sandbox could rename a folder above
    // the workspace and plant another for the next run: refused wherever it lies. A null or empty writable entry is skipped.
    [Theory]
    [InlineData("under the home")]
    [InlineData("under /tmp")]
    [InlineData("outside the home")]
    public void AWorkspaceInsideAWritableRoot_IsRefused(string placement)
    {
        string writable = placement switch
        {
            "under the home" => Folder("home", "work"),
            "under /tmp" => Directory.CreateDirectory(Path.Combine(_tmpRoot, "repo")).FullName,
            _ => Folder("repo"),
        };
        string workspace = Directory.CreateDirectory(Path.Combine(writable, "ws")).FullName;
        Assert.SkipUnless(PathHelper.ResolveFinal(workspace) == workspace, $"{workspace} is reached through a link on this host");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ProfileWorkspaceBind.Close(workspace, Home, [null, string.Empty, writable], Subject));

        Assert.StartsWith($"{What} {workspace} lies inside a root {Subject} binds writable; ", refusal.Message, StringComparison.Ordinal);
        Assert.EndsWith("(decision 0009, #1447)", refusal.Message, StringComparison.Ordinal);
    }

    // The closed /tmp and /run themselves (all of /run since #1465, so /run/user too), and a folder under /tmp: the sandbox
    // mounts its own tmpfs there, so it never reaches them writable - no bind, but pinned. No $HOME in the plan: the fixture
    // home may lie under TMPDIR=/tmp, and the rows judge the tmpfs mounts alone.
    [Theory]
    [InlineData("/tmp")]
    [InlineData("/run")]
    [InlineData("/run/user")]
    [InlineData("under /tmp")]
    public void AWorkspaceUnderAClosedTmpfs_IsNotBound_ButPinned(string placement)
    {
        Assert.SkipUnless(placement is "under /tmp" || Directory.Exists(placement), $"this host has no {placement}");
        string workspace = placement is "under /tmp" ? Directory.CreateDirectory(Path.Combine(_tmpRoot, "ws")).FullName : placement;
        Assert.SkipUnless(PathHelper.ResolveFinal(workspace) == workspace, $"{workspace} is a link on this host");

        ToolClosedPaths closed = ProfileWorkspaceBind.Close(workspace, home: null, [], Subject);

        Assert.Empty(closed.ReadOnly);
        AssertPinnedBySpelling(closed, workspace);
    }

    // The pin holds the directory the spelling named at plan time: a workspace under the $HOME (the one placement outside the
    // tmpfs mounts that needs no root-only parents) renamed away with another planted at its name, or the folder above it
    // replaced the same way, fails the comparison after the sandbox, naming the spelling. (A repointed link cannot be planned:
    // a linked spelling is refused.)
    [Theory]
    [InlineData("the workspace")]
    [InlineData("the folder above it")]
    public void AWorkspaceUnderTheHomeReplacedAfterThePlan_FailsThePin(string replaced)
    {
        string spelling = Folder("home", "above", "ws");
        ToolClosedPaths closed = Close(spelling, Folder("repo"));
        SandboxRootPin.RequireUnchanged(closed.Pins, SandboxRootPin.BeforeStart);

        string moved = replaced is "the workspace" ? spelling : Path.Combine(Home, "above");
        Directory.Move(moved, moved + "-moved");
        _ = Directory.CreateDirectory(spelling);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.RequireUnchanged(closed.Pins, SandboxRootPin.AfterExit));
        Assert.Contains(spelling, refusal.Message, StringComparison.Ordinal);
    }

    // A relative spelling would resolve against the gate's working directory.
    [Theory]
    [InlineData("ws")]
    [InlineData("a/ws")]
    public void ARelativeWorkspace_IsRefused(string workspace) =>
        Assert.StartsWith($"{What} {workspace} is not a fully qualified path; {Subject} ", Refusal(workspace), StringComparison.Ordinal);

    // A spelling through a link cycle has no real path.
    [Fact]
    public void AWorkspaceThatCannotBeResolved_IsRefused()
    {
        string first = Path.Combine(_root, "cycle-a");
        _ = File.CreateSymbolicLink(first, Path.Combine(_root, "cycle-b"));
        _ = File.CreateSymbolicLink(Path.Combine(_root, "cycle-b"), first);
        string workspace = Path.Combine(first, "ws");

        Assert.StartsWith($"{What} {workspace} cannot be resolved to a real path ", Refusal(workspace), StringComparison.Ordinal);
    }

    [Fact]
    public void TheFileSystemRoot_IsRefused() =>
        Assert.StartsWith($"{What} / is a file system root; ", Refusal("/"), StringComparison.Ordinal);

    [Theory]
    [InlineData("file")]
    [InlineData("missing")]
    public void AWorkspaceThatIsNotADirectory_IsRefused(string shape)
    {
        string workspace = Path.Combine(_root, "ws");
        if (shape is "file")
        {
            File.WriteAllText(workspace, "not a folder");
        }

        Assert.StartsWith($"{What} {workspace} is not a directory; ", Refusal(workspace), StringComparison.Ordinal);
    }

    // A workspace over the $HOME would close the writable throwaways mounted inside the read-only $HOME bind.
    [Theory]
    [InlineData("is the home")]
    [InlineData("contains the home")]
    public void AWorkspaceThatIsOrContainsTheHome_IsRefused(string shape)
    {
        string workspace = shape is "is the home" ? Home : _root;

        Assert.StartsWith($"{What} {workspace} is or contains the real $HOME {Home}; ", Refusal(workspace), StringComparison.Ordinal);
    }

    // The workspace is a writable root, contains one by its real path, or contains one only by its spelling (a link under the
    // workspace that names a folder elsewhere): the read-only bind would close the writable root.
    [Theory]
    [InlineData("equal")]
    [InlineData("contains")]
    [InlineData("contains by its spelling")]
    public void AWorkspaceThatIsOrContainsAWritableRoot_IsRefused(string shape)
    {
        string workspace = Folder("ws");
        string writable = shape switch
        {
            "equal" => workspace,
            "contains" => Folder("ws", "repo"),
            _ => File.CreateSymbolicLink(Path.Combine(workspace, "link"), Folder("elsewhere")).FullName,
        };

        Assert.StartsWith($"{What} {workspace} is or contains {writable}, a root {Subject} binds writable; ", Refusal(workspace, writable), StringComparison.Ordinal);
    }
}
