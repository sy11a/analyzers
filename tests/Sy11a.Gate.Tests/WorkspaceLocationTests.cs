using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class WorkspaceLocationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-wl-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void PathWithGitSegment_IsInside()
    {
        string workspace = Path.Combine(_root, "repo", ".git", "ws");
        _ = Directory.CreateDirectory(workspace);

        Assert.True(WorkspaceLocation.IsInsideAnyRepository(workspace));
    }

    [Fact]
    public void PlainTempDirectory_IsNotInside()
    {
        Assert.SkipWhen(WorkspaceLocation.IsInsideAnyRepository(Path.GetTempPath()), "the temp root sits inside a repository");

        string workspace = Path.Combine(_root, "plain", "ws");
        _ = Directory.CreateDirectory(workspace);

        Assert.False(WorkspaceLocation.IsInsideAnyRepository(workspace));
    }

    [Fact]
    public async Task DirectoryUnderAncestorWithGitFile_IsInsideAsync()
    {
        string repo = Path.Combine(_root, "worktree");
        string workspace = Path.Combine(repo, "a", "ws");
        _ = Directory.CreateDirectory(workspace);
        await File.WriteAllTextAsync(Path.Combine(repo, ".git"), "gitdir: ../elsewhere", TestContext.Current.CancellationToken);

        Assert.True(WorkspaceLocation.IsInsideAnyRepository(workspace));
    }

    [Fact]
    public void SymlinkOutsideRepositoriesPointingIntoOne_IsInside()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        Assert.SkipWhen(WorkspaceLocation.IsInsideAnyRepository(Path.GetTempPath()), "the temp root sits inside a repository");

        string repoWorkspace = Path.Combine(_root, "repo", "ws");
        _ = Directory.CreateDirectory(Path.Combine(_root, "repo", ".git"));
        _ = Directory.CreateDirectory(repoWorkspace);
        string outside = Directory.CreateTempSubdirectory("sy11a-wl-out-").FullName;
        try
        {
            string link = Path.Combine(outside, "link");
            _ = Directory.CreateSymbolicLink(link, repoWorkspace);

            Assert.True(WorkspaceLocation.IsInsideAnyRepository(link));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void EnsureOutsideRepository_RefusesTheRepositoryItselfAndASubdirectory()
    {
        string repo = Path.Combine(_root, "repo");
        string sub = Path.Combine(repo, "sub");
        _ = Directory.CreateDirectory(sub);

        WorkspaceException same = Assert.Throws<WorkspaceException>(() => WorkspaceLocation.EnsureOutsideRepository(repo, repo));
        WorkspaceException nested = Assert.Throws<WorkspaceException>(() => WorkspaceLocation.EnsureOutsideRepository(sub, repo));

        Assert.Contains("must not be inside the repository", same.Message, StringComparison.Ordinal);
        Assert.Contains("must not be inside the repository", nested.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureOutsideRepository_AcceptsASibling()
    {
        string repo = Path.Combine(_root, "repo");
        string sibling = Path.Combine(_root, "repo-sibling");
        _ = Directory.CreateDirectory(repo);
        _ = Directory.CreateDirectory(sibling);

        WorkspaceLocation.EnsureOutsideRepository(sibling, repo);
    }

    // _root/a and _root/b link to each other; the returned path is a directory spelled through the cycle.
    private string PathThroughALinkCycle(string leaf)
    {
        _ = Directory.CreateSymbolicLink(Path.Combine(_root, "a"), Path.Combine(_root, "b"));
        _ = Directory.CreateSymbolicLink(Path.Combine(_root, "b"), Path.Combine(_root, "a"));
        return Path.Combine(_root, "a", leaf);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnsureOutsideRepository_AWorkspaceOrARepositoryInALinkCycle_ThrowsWorkspaceException(bool cycleIsTheWorkspace)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");

        string real = Directory.CreateDirectory(Path.Combine(_root, "real")).FullName;
        string cyclic = PathThroughALinkCycle("dir");

        WorkspaceException exception = Assert.Throws<WorkspaceException>(
            () => WorkspaceLocation.EnsureOutsideRepository(cycleIsTheWorkspace ? cyclic : real, cycleIsTheWorkspace ? real : cyclic));

        Assert.Contains("cannot be resolved", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IsInsideAnyRepository_AWorkspaceInALinkCycle_IsInside()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");

        Assert.True(WorkspaceLocation.IsInsideAnyRepository(PathThroughALinkCycle("ws")));
    }
}
