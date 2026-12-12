using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The guard and the path canonicalizer on real directories and symlinks under a folder in literal /tmp (the
// guard only binds below /tmp, and TMPDIR may point elsewhere).
public sealed class NuGetPackagesBindGuardTests : IDisposable
{
    private readonly string _root = Path.Combine("/tmp", "sy11a-test-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _extraDirectories = [];

    public NuGetPackagesBindGuardTests()
    {
        _ = Directory.CreateDirectory(Repository);
        _ = Directory.CreateDirectory(Run);
    }

    private string Repository => Path.Combine(_root, "repo");

    private string Run => Path.Combine(_root, "run");

    public void Dispose()
    {
        foreach (string directory in _extraDirectories.Append(_root))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private string Dir(string relative)
    {
        string path = Path.Combine(_root, relative);
        _ = Directory.CreateDirectory(path);
        return path;
    }

    private string Link(string relative, string target)
    {
        string path = Path.Combine(_root, relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _ = Directory.CreateSymbolicLink(path, target);
        return path;
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("/tmp", null)]
    [InlineData("/tmp/", null)]
    [InlineData("/home/x/.nuget/packages", null)]
    [InlineData("packages/", "packages")]
    [InlineData("packages", "packages")]
    [InlineData("repo", null)]
    [InlineData(".", null)]
    [InlineData("run", null)]
    [InlineData("repo/packages", "repo/packages")]
    [InlineData("repo2", "repo2")]
    [InlineData("missing", null)]
    public void GuardNuGetPackagesBind_BindsOnlyAnExistingFolderStrictlyUnderTmpDisjointFromTheRepositoryAndTheRunDirectory(
        string? packages, string? expected)
    {
        _ = Dir("packages");
        _ = Dir("repo/packages");
        _ = Dir("repo2");
        string? raw = packages is null or "" || Path.IsPathRooted(packages) ? packages : Path.Combine(_root, packages);

        (string CanonicalSource, string RawDestination)? bind = StrykerRunner.GuardNuGetPackagesBind(raw, Repository, Run);

        if (expected is null)
        {
            Assert.Null(bind);
        }
        else
        {
            string full = Path.Combine(_root, expected);
            Assert.Equal((full, full), bind);
        }
    }

    [Fact]
    public void GuardNuGetPackagesBind_ReturnsTheSamePathAsSourceAndDestinationForACanonicalFolder()
    {
        string packages = Dir("packages");

        (string CanonicalSource, string RawDestination)? bind = StrykerRunner.GuardNuGetPackagesBind(packages, Repository, Run);

        Assert.Equal((packages, packages), bind);
    }

    [Fact]
    public void GuardNuGetPackagesBind_FollowsAnIntermediateLinkToTmpAndKeepsTheRawDestination()
    {
        string name = "sy11a-test-" + Guid.NewGuid().ToString("N");
        string target = Path.Combine("/tmp", name);
        _ = Directory.CreateDirectory(target);
        _extraDirectories.Add(target);
        string viaLink = Path.Combine(Link("a", "/tmp"), name);

        (string CanonicalSource, string RawDestination)? bind = StrykerRunner.GuardNuGetPackagesBind(viaLink, Repository, Run);

        Assert.Equal((target, viaLink), bind);
    }

    [Fact]
    public void GuardNuGetPackagesBind_RejectsALinkWhoseTargetContainsTheRepositoryEvenThoughTheRawPathDoesNot()
    {
        string viaLink = Link("up", _root);

        Assert.Null(StrykerRunner.GuardNuGetPackagesBind(viaLink, Repository, Run));
    }

    [Fact]
    public void GuardNuGetPackagesBind_RejectsALinkLoop()
    {
        string loop = Link("l1", "l2");
        _ = Link("l2", "l1");

        Assert.Null(StrykerRunner.GuardNuGetPackagesBind(loop, Repository, Run));
    }

    [Fact]
    public void GuardNuGetPackagesBind_RejectsALinkToTmpItself()
    {
        string viaLink = Link("tmp-link", "/tmp");

        Assert.Null(StrykerRunner.GuardNuGetPackagesBind(viaLink, Repository, Run));
    }

    [Fact]
    public void CanonicalizePath_ResolvesARelativeLinkAgainstItsParent()
    {
        _ = Dir("b/x");
        string viaLink = Path.Combine(Link("a", "b"), "x");

        Assert.Equal(Path.Combine(_root, "b", "x"), StrykerRunner.CanonicalizePath(viaLink));
    }

    [Fact]
    public void CanonicalizePath_ResolvesAnAbsoluteLinkWhoseTargetGoesThroughAnotherLink()
    {
        _ = Dir("b/x");
        _ = Link("a", "b");
        string viaLink = Path.Combine(Link("c", Path.Combine(_root, "a")), "x");

        Assert.Equal(Path.Combine(_root, "b", "x"), StrykerRunner.CanonicalizePath(viaLink));
    }

    [Fact]
    public void CanonicalizePath_AppliesDotDotInALinkTargetToTheResolvedLink()
    {
        _ = Dir("sub/deep");
        _ = Link("deep-link", "sub/deep");
        string viaLink = Link("up-link", "deep-link/..");

        Assert.Equal(Path.Combine(_root, "sub"), StrykerRunner.CanonicalizePath(viaLink));
    }

    [Fact]
    public void CanonicalizePath_AppliesDotDotAfterALinkToTheLinkTargetNotToTheLinkParent()
    {
        _ = Dir("sub/deep");
        _ = Dir("sub/other");
        string link = Link("deep-link", "sub/deep");

        Assert.Equal(Path.Combine(_root, "sub", "other"), StrykerRunner.CanonicalizePath(link + "/../other"));
    }

    [Fact]
    public void CanonicalizePath_ReturnsNullForAMissingComponent()
        => Assert.Null(StrykerRunner.CanonicalizePath(Path.Combine(_root, "missing", "x")));

    [Fact]
    public void CanonicalizePath_ReturnsNullForALinkLoop()
    {
        _ = Link("l1", "l2");
        _ = Link("l2", "l1");

        Assert.Null(StrykerRunner.CanonicalizePath(Path.Combine(_root, "l1")));
    }
}
