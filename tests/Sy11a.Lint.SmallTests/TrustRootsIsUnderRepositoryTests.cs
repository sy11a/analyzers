using Sy11a.Gate;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #840: <see cref="TrustRoots.IsUnderRepository(string, string)"/> compares against the canonical (link-resolved) repository root,
/// matches only at a path-segment boundary, handles a root of "/" and fails closed on an unresolvable root.
/// </summary>
public sealed class TrustRootsIsUnderRepositoryTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-underrepo-").FullName;

    public void Dispose() => Directory.Delete(_base, recursive: true);

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_base, name)).FullName;

    private static void Link(string link, string target)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix link spellings");
        try
        {
            _ = Directory.CreateSymbolicLink(link, target);
        }
        catch (IOException)
        {
            Assert.Skip("symbolic links cannot be created here");
        }
    }

    [Fact]
    public void ACandidateInsideTheRoot_IsUnder()
    {
        string repo = Dir("repo");
        Assert.True(TrustRoots.IsUnderRepository(Path.Combine(repo, "src", "x.dll"), repo));
    }

    [Fact]
    public void TheRootItself_IsUnder()
    {
        string repo = Dir("repo");
        Assert.True(TrustRoots.IsUnderRepository(repo, repo));
    }

    [Fact]
    public void ASiblingSharingThePrefix_IsNotUnder()
    {
        string repo = Dir("repo");
        string evil = Dir("repo-evil");
        Assert.False(TrustRoots.IsUnderRepository(Path.Combine(evil, "x.dll"), repo));
    }

    [Fact]
    public void ARootWithATrailingSeparator_StillMatchesInsideAndNotTheSibling()
    {
        string repo = Dir("repo");
        string evil = Dir("repo-evil");
        string spelled = repo + Path.DirectorySeparatorChar;
        Assert.True(TrustRoots.IsUnderRepository(Path.Combine(repo, "x.dll"), spelled));
        Assert.False(TrustRoots.IsUnderRepository(Path.Combine(evil, "x.dll"), spelled));
    }

    [Fact]
    public void ARootThatIsALink_IsComparedByItsResolvedTarget()
    {
        string repo = Dir("repo");
        string link = Path.Combine(_base, "repo-link");
        Link(link, repo);
        string resolvedInside = PathHelper.ResolveFinal(Path.Combine(repo, "x.dll"))!;
        Assert.True(TrustRoots.IsUnderRepository(resolvedInside, link));
        Assert.False(TrustRoots.IsUnderRepository(Path.Combine(Dir("other"), "x.dll"), link));
    }

    [Fact]
    public void ARootOfSlash_CoversEveryAbsolutePath_WithoutADoubleSlashPrefix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "no '/' root on Windows");
        Assert.True(TrustRoots.IsUnderRepository("/usr/lib/x.dll", "/"));
        Assert.True(TrustRoots.IsUnderRepository("/", "/"));
    }

    [Fact]
    public void AnEmptyRoot_MatchesNothing()
        => Assert.False(TrustRoots.IsUnderRepository(Path.Combine(_base, "x.dll"), string.Empty));

    [Fact]
    public void AnUnresolvableRoot_Denies()
    {
        string a = LinkCycle.In(_base);
        Assert.True(TrustRoots.IsUnderRepository(Path.Combine(Dir("outside"), "x.dll"), Path.Combine(a, "repo")));
    }

    [Fact]
    public void RefuseForeignPackageDir_TheRootItselfAndASiblingPrefix_AreRefused_AnInnerDirIsAccepted()
    {
        string root = Dir("packages");
        string inner = Directory.CreateDirectory(Path.Combine(root, "id", "1.0.0")).FullName;
        string sibling = Dir("packages-evil");
        PolicyPackage package = new("id", "1.0.0");

        List<ToolProblem> problems = [];
        Assert.True(InjectPackages.RefuseForeignPackageDir(package, root, inner, problems));
        Assert.Empty(problems);
        Assert.False(InjectPackages.RefuseForeignPackageDir(package, root, root, problems));
        Assert.False(InjectPackages.RefuseForeignPackageDir(package, root, sibling, problems));
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void UnresolvableReason_IsTheOneWording() =>
        Assert.Equal("a link cycle, a chain of more than 40 links, or access denied on a link", PathHelper.UnresolvableReason);
}
