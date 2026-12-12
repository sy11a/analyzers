using Sy11a.Gate;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1456, in a real bwrap: the folders above the restore's $HOME are mount points in both the restore and the build sandbox,
/// so sandboxed code cannot rename one away and plant another $HOME at the old spelling for the next run. The fixture home is
/// <c>&lt;root&gt;/g/p/home</c> with the repository at <c>&lt;root&gt;/repo</c>: <c>g</c> and <c>p</c> are the test's own folders
/// (so before #1456 the rename moved only them), and the probe files land in the writable repository, which neither rename
/// touches. The control shows nothing became read-only: a folder made in <c>g</c> renames, and a file is written there. The
/// rows skip where bwrap is missing, untrusted or user namespaces are blocked.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
public sealed class HomeAncestorMountSandboxTests : IDisposable
{
    private readonly RunTreeFixture _tree = new("sy11a-home-ancestors-", Path.Combine("g", "p", "home"));

    private readonly string _dotnet = RealPackages.RealDotnet();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Parent => Path.GetDirectoryName(_tree.Home)!;

    private string Grandparent => Path.GetDirectoryName(Parent)!;

    public void Dispose() => _tree.Dispose();

    // `mv x x.moved` of $HOME's parent (p) or grandparent (g) fails with EBUSY, the folder stays where it was, and the host's
    // $HOME is the same directory afterwards.
    [Theory]
    [InlineData("p", RunTreeFixture.TheRestore)]
    [InlineData("p", RunTreeFixture.TheBuild)]
    [InlineData("g", RunTreeFixture.TheRestore)]
    [InlineData("g", RunTreeFixture.TheBuild)]
    public async Task AFolderAboveTheHome_CannotBeRenamedAwayAsync(string folder, string plan)
    {
        string bubblewrap = await _tree.RequireUsableBubblewrapAsync(Token);
        string target = folder is "p" ? Parent : Grandparent;
        string moved = target + ".moved";
        ulong inode = HomeInode();
        BuildSandbox sandbox = _tree.Plan(plan, _tree.Request(Path.GetDirectoryName(_dotnet) ?? _dotnet, _dotnet), bubblewrap);
        string command = $"LC_ALL=C /bin/mv '{target}' '{moved}' 2> '{_tree.Probe("mv.err")}'; echo $? > '{_tree.Probe("mv.rc")}'";

        BuildProcessResult result = await _tree.RunShellAsync(sandbox, command, Token);

        Assert.Equal(0, result.ExitCode);
        Assert.NotEqual("0", _tree.ReadProbe("mv.rc"), StringComparer.Ordinal);
        Assert.Contains("Device or resource busy", _tree.ReadProbe("mv.err"), StringComparison.Ordinal);
        Assert.True(Directory.Exists(target), "the sandbox renamed a folder above $HOME away: " + target);
        Assert.False(Directory.Exists(moved), "the renamed folder reached the host: " + moved);
        Assert.Equal(inode, HomeInode());
    }

    // The control: in the same plans the folders above $HOME stay writable - a folder made in g renames, and a file is written
    // in g - so the mount points closed the rename of the ancestors only.
    [Theory]
    [InlineData(RunTreeFixture.TheRestore)]
    [InlineData(RunTreeFixture.TheBuild)]
    public async Task TheFoldersAboveTheHome_StayWritableAsync(string plan)
    {
        string bubblewrap = await _tree.RequireUsableBubblewrapAsync(Token);
        string sibling = Path.Combine(Grandparent, "sibling");
        string file = Path.Combine(Grandparent, "written");
        BuildSandbox sandbox = _tree.Plan(plan, _tree.Request(Path.GetDirectoryName(_dotnet) ?? _dotnet, _dotnet), bubblewrap);
        string command = $"/bin/mkdir '{sibling}' && /bin/mv '{sibling}' '{sibling}.renamed'; echo $? > '{_tree.Probe("rename.rc")}'; "
            + $"echo probe > '{file}'; echo $? > '{_tree.Probe("write.rc")}'";

        BuildProcessResult result = await _tree.RunShellAsync(sandbox, command, Token);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("0", _tree.ReadProbe("rename.rc"));
        Assert.Equal("0", _tree.ReadProbe("write.rc"));
        Assert.True(Directory.Exists(sibling + ".renamed"), "the folder made in g was not renamed on the host.");
        Assert.Equal("probe", (await File.ReadAllTextAsync(file, Token)).Trim());
    }

    private ulong HomeInode() => SandboxRootPin.Take(_tree.Home, "the fixture home", "none").Inode;
}
