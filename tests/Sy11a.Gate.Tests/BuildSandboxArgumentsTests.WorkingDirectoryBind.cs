namespace Sy11a.Gate.Tests;

// #1396: the build working directory is one of the plan's writable paths, and a bind of its own makes it a mount point that
// bwrap resolves by its spelling in every sandbox of the run. When another writable path of the list is a proper ancestor
// (the repository, the run directory, the restore's packages root), the working directory is writable through that bind
// already, so the builder gives it no bind of its own; --chdir still names its spelling. At a root, or outside every root, it
// keeps its bind.
public sealed partial class BuildSandboxArgumentsTests
{
    // The writable roots of the shape the plan hands in: the repository, the run directory and the restore's packages root.
    private static readonly string[] _writableRootNames = ["repository", "run", "packages"];

    // The working directory below each root gets no bind of its own; the controls - one that IS a root (bound once, as that
    // root), one outside every root, and one whose spelling only starts with a root's name (a sibling, not a descendant) -
    // keep theirs. Every root stays bound once, and --chdir names the working directory as spelled.
    [Theory]
    [InlineData("repository/a/b", 0)]
    [InlineData("run/a/b", 0)]
    [InlineData("packages/a/b", 0)]
    [InlineData("repository", 1)]
    [InlineData("elsewhere/a", 1)]
    [InlineData("repository-x/a", 1)]
    public void Build_TheWorkingDirectoryGetsItsOwnBindOnlyOutsideTheWritableRootsAbove(string relativeWork, int writableBinds)
    {
        using TempDirectory temp = new();
        string[] roots = [.. _writableRootNames.Select(name => Directory.CreateDirectory(temp.Combine(name)).FullName)];
        string work = Directory.CreateDirectory(temp.Combine(relativeWork.Split('/'))).FullName;

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [roots[0], work, roots[1], roots[2]], Bubblewrap), work, "/usr/bin/dotnet", ["build"]);
        List<string> list = [.. arguments];

        Assert.Equal(writableBinds, IdentityBindCount(list, "--bind", work));
        Assert.All(roots, root => Assert.Equal(1, IdentityBindCount(list, "--bind", root)));
        Assert.Equal(work, list[list.IndexOf("--chdir") + 1]);
    }

    // #1396's review, minor 1: a writable root spelled through a link above it (<temp>/repo-link -> <temp>/repository) still
    // covers the working directory spelled by its real path below that root (getcwd reports the real path), so the builder
    // drops its own bind there too; the root stays bound once, by its spelling, and --chdir names the working directory.
    [Fact]
    public void Build_AWorkingDirectoryByItsRealPathUnderARootSpelledThroughALink_GetsNoBindOfItsOwn()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "real symlinks, Linux only");
        using TempDirectory temp = new();
        string realRoot = Directory.CreateDirectory(temp.Combine("repository")).FullName;
        string root = Directory.CreateSymbolicLink(temp.Combine("repo-link"), realRoot).FullName;
        string run = Directory.CreateDirectory(temp.Combine("run")).FullName;
        string work = Directory.CreateDirectory(temp.Combine("repository", "a", "b")).FullName;

        List<string> list = [.. BuildSandboxArguments.Build(new BuildSandbox([], [root, work, run], Bubblewrap), work, "/usr/bin/dotnet", ["build"])];

        Assert.Equal(0, IdentityBindCount(list, "--bind", work));
        Assert.Equal(1, IdentityBindCount(list, "--bind", root));
        Assert.Equal(1, IdentityBindCount(list, "--bind", run));
        Assert.Equal(work, list[list.IndexOf("--chdir") + 1]);
    }

    // The working directory's own entry is no root of itself: one that is a link to one of its spelled ancestors
    // (<temp>/x/y/w -> <temp>/x) resolves to a proper ancestor of its own spelling, and still keeps its bind, since no other
    // writable path of the list contains it.
    [Fact]
    public void Build_AWorkingDirectoryLinkingToOneOfItsSpelledAncestors_KeepsItsOwnBind()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "real symlinks, Linux only");
        using TempDirectory temp = new();
        string ancestor = Directory.CreateDirectory(temp.Combine("x")).FullName;
        _ = Directory.CreateDirectory(temp.Combine("x", "y"));
        string work = Directory.CreateSymbolicLink(temp.Combine("x", "y", "w"), ancestor).FullName;
        string run = Directory.CreateDirectory(temp.Combine("run")).FullName;

        List<string> list = [.. BuildSandboxArguments.Build(new BuildSandbox([], [work, run], Bubblewrap), work, "/usr/bin/dotnet", ["build"])];

        Assert.Equal(1, IdentityBindCount(list, "--bind", work));
        Assert.Equal(1, IdentityBindCount(list, "--bind", run));
        Assert.Equal(work, list[list.IndexOf("--chdir") + 1]);
    }
}
