using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class WorkspaceTempRootTests
{
    private const string Prefix = "sy11a-temproot-test-";

    [Fact]
    public void Create_ReturnsAnExistingPrefixedDirectoryOutsideTheRepository()
    {
        using TempDirectory repository = new();
        string created = WorkspaceTempRoot.Create(repository.Path, Prefix);
        try
        {
            Assert.True(Directory.Exists(created));
            Assert.StartsWith(Prefix, Path.GetFileName(created), StringComparison.Ordinal);
            Assert.False(created.StartsWith(repository.Path, StringComparison.Ordinal));
        }
        finally
        {
            WorkspaceTempRoot.Delete(created);
        }
    }

    [Fact]
    public void Delete_RemovesTheDirectoryWithItsContentAndIgnoresAMissingOne()
    {
        using TempDirectory repository = new();
        string created = WorkspaceTempRoot.Create(repository.Path, Prefix);
        File.WriteAllText(Path.Combine(created, "f.txt"), "x");

        WorkspaceTempRoot.Delete(created);
        WorkspaceTempRoot.Delete(created);

        Assert.False(Directory.Exists(created));
    }

    [Fact]
    public void Create_ARepositoryContainingTheTempDirectoryThrowsAndLeavesNothingBehind()
    {
        string tempParent = Path.GetFullPath(Path.GetTempPath());
        HashSet<string> before = [with(global::System.StringComparer.Ordinal), .. Directory.EnumerateDirectories(tempParent, Prefix + "*")];

        WorkspaceException exception = Assert.Throws<WorkspaceException>(() => WorkspaceTempRoot.Create(tempParent, Prefix));

        Assert.Contains("lies inside the repository", exception.Message, StringComparison.Ordinal);
        Assert.Contains("set TMPDIR to a directory outside the repository", exception.Message, StringComparison.Ordinal);
        Assert.All(Directory.EnumerateDirectories(tempParent, Prefix + "*"), d => Assert.Contains(d, before));
    }

    [Fact]
    public void IsOutside_ADirectoryBesideTheRepository_IsOutside()
    {
        using TempDirectory repository = new();
        using TempDirectory other = new();

        Assert.True(AffectedTempRoot.IsOutside(other.Path, repository.Path));
    }

    [Fact]
    public void IsOutside_TheRepositoryItselfAndADirectoryBelowIt_AreNotOutside()
    {
        using TempDirectory repository = new();
        string below = Directory.CreateDirectory(Path.Combine(repository.Path, "below")).FullName;

        Assert.False(AffectedTempRoot.IsOutside(repository.Path, repository.Path));
        Assert.False(AffectedTempRoot.IsOutside(below, repository.Path));
    }

    // Like the test above, the repository is the OS temp directory, so the temp root lands inside it without any TMPDIR change.
    [Fact]
    public void TryCreateOutside_ARepositoryContainingTheTempDirectoryReturnsFalseAndRemovesTheDirectory()
    {
        string tempParent = Path.GetFullPath(Path.GetTempPath());

        bool outside = AffectedTempRoot.TryCreateOutside(tempParent, Prefix, out string tempRoot);

        Assert.False(outside);
        Assert.StartsWith(Prefix, Path.GetFileName(tempRoot), StringComparison.Ordinal);
        Assert.False(Directory.Exists(tempRoot));
    }

    [Fact]
    public void TryCreateOutside_ARepositoryOutsideTheTempDirectoryReturnsTrueWithAnExistingDirectory()
    {
        using TempDirectory repository = new();

        bool outside = AffectedTempRoot.TryCreateOutside(repository.Path, Prefix, out string tempRoot);
        try
        {
            Assert.True(outside);
            Assert.True(Directory.Exists(tempRoot));
            Assert.StartsWith(Prefix, Path.GetFileName(tempRoot), StringComparison.Ordinal);
        }
        finally
        {
            AffectedTempRoot.Delete(tempRoot);
        }

        Assert.False(Directory.Exists(tempRoot));
    }

    // repository/a and repository/b link to each other, and the repository is spelled through them.
    private static string RepositoryThroughALinkCycle(TempDirectory temp)
    {
        _ = Directory.CreateSymbolicLink(temp.Combine("a"), temp.Combine("b"));
        _ = Directory.CreateSymbolicLink(temp.Combine("b"), temp.Combine("a"));
        return temp.Combine("a", "repo");
    }

    [Fact]
    public void TryCreateOutside_ARepositorySpelledThroughALinkCycleReturnsFalseAndRemovesTheDirectory()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");

        using TempDirectory temp = new();

        bool outside = AffectedTempRoot.TryCreateOutside(RepositoryThroughALinkCycle(temp), Prefix, out string tempRoot);

        Assert.False(outside);
        Assert.False(Directory.Exists(tempRoot));
    }

    [Fact]
    public void Create_ARepositorySpelledThroughALinkCycleThrowsAndLeavesNothingBehind()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");

        using TempDirectory temp = new();
        string tempParent = Path.GetFullPath(Path.GetTempPath());
        HashSet<string> before = [with(global::System.StringComparer.Ordinal), .. Directory.EnumerateDirectories(tempParent, Prefix + "*")];

        _ = Assert.Throws<WorkspaceException>(() => WorkspaceTempRoot.Create(RepositoryThroughALinkCycle(temp), Prefix));

        Assert.All(Directory.EnumerateDirectories(tempParent, Prefix + "*"), d => Assert.Contains(d, before));
    }
}
