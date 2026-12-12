using System.Diagnostics;
using System.Globalization;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// Where git is (#794): <see cref="GitExecutable.Resolve"/> takes the first absolute <c>PATH</c> entry holding git that is
/// neither at or below the current directory nor at or below the nearest repository root of the given directory, in the
/// lexical and the real spelling of each, and answers with the path built from the entry's real directory. The <c>PATH</c>
/// and the current directory are process wide: every test sets both and puts them back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitExecutableTests : IDisposable
{
    private readonly ProcessStateScope _state = new();

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-gitexe-").FullName);

    public GitExecutableTests()
    {
        _ = Directory.CreateDirectory(Outside);
        Directory.SetCurrentDirectory(Outside);
    }

    private static string GitName => OperatingSystem.IsWindows() ? "git.exe" : "git";

    // A plain directory outside every fixture repository: the current directory unless a test moves it.
    private string Outside => Path.Combine(_base, "outside");

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private static string PlantGit(string directory) => PlantedGit.Plant(directory, "#!/bin/sh\nexit 0\n");

    // The directory of the git that is outside every fixture repository, and a git planted in it.
    private string ToolsDirectory => Path.Combine(_base, "tools");

    private string PlantOutsideGit() => PlantGit(ToolsDirectory);

    // The path is the entries then the tools directory with the outside git: that git is what Resolve answers for the start.
    private void AssertOutsideGitWins(string? start, params string[] entriesBeforeTools)
    {
        string outsideGit = PlantOutsideGit();
        ProcessStateScope.SetPath([.. entriesBeforeTools, ToolsDirectory]);

        Assert.Equal(outsideGit, GitExecutable.Resolve(start));
    }

    // Resolve under a stopwatch: the answer and the check that it came quickly.
    private static string? ResolveQuickly(string start)
    {
        Stopwatch watch = Stopwatch.StartNew();

        string? resolved = GitExecutable.Resolve(start);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "resolution took " + watch.Elapsed.ToString("c", CultureInfo.InvariantCulture));
        return resolved;
    }

    private static void SkipWithoutSymbolicLinks()
        => Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");

    // A link under the base directory to the target; returns the link.
    private string CreateLink(string name, string target)
    {
        string link = Path.Combine(_base, name);
        _ = Directory.CreateSymbolicLink(link, target);
        return link;
    }

    // Two links that lead to each other.
    private (string LoopA, string LoopB) CreateLoop()
    {
        string loopA = Path.Combine(_base, "loop-a");
        string loopB = Path.Combine(_base, "loop-b");
        _ = Directory.CreateSymbolicLink(loopA, loopB);
        _ = Directory.CreateSymbolicLink(loopB, loopA);
        return (loopA, loopB);
    }

    // A repository and a linked spelling of its root.
    private (string Repository, string LinkedRoot) CreateLinkedRepository()
    {
        string repository = CreateRepository("repo");
        return (repository, CreateLink("repo-link", repository));
    }

    // A repository root (a `.git` directory) with a git planted in its bin directory and a src directory.
    private string CreateRepository(params string[] parts)
    {
        string root = Path.Combine([_base, .. parts]);
        _ = Directory.CreateDirectory(Path.Combine(root, ".git"));
        _ = Directory.CreateDirectory(Path.Combine(root, "src"));
        _ = PlantGit(Path.Combine(root, "bin"));
        return root;
    }

    [Fact]
    public void T1_FromTheSrcDirectory_TheBinOfTheRepositoryIsSkippedAndAnOutsideEntryIsReturned()
    {
        string repository = CreateRepository("repo");

        AssertOutsideGitWins(Path.Combine(repository, "src"), Path.Combine(repository, "bin"));
    }

    [Fact]
    public void T1_WithTheCurrentDirectoryInsideTheRepository_TheBinOfTheRepositoryIsStillSkipped()
    {
        string repository = CreateRepository("repo");
        string outsideGit = PlantOutsideGit();
        _ = PlantGit(Path.Combine(repository, "src", "tools"));
        Directory.SetCurrentDirectory(Path.Combine(repository, "src"));
        ProcessStateScope.SetPath(
            Path.Combine(repository, "src", "tools"),
            Path.Combine(repository, "bin"),
            ToolsDirectory);

        Assert.Equal(outsideGit, GitExecutable.Resolve(Path.Combine(repository, "src")));
    }

    [Fact]
    public void T1_WithoutARepositoryRoot_OnlyTheCurrentDirectoryIsSkipped()
    {
        string repository = CreateRepository("repo");
        _ = PlantOutsideGit();
        ProcessStateScope.SetPath(Path.Combine(repository, "bin"), ToolsDirectory);

        Assert.Equal(Path.Combine(repository, "bin", GitName), GitExecutable.Resolve());
    }

    [Fact]
    public void T2_TheNearestRepositoryRootWins_AndTheBinOfAnOuterRepositoryIsStillACandidate()
    {
        string home = CreateRepository("home");
        string inner = CreateRepository("home", "work", "inner");
        ProcessStateScope.SetPath(Path.Combine(inner, "bin"), Path.Combine(home, "bin"));

        Assert.Equal(Path.Combine(home, "bin", GitName), GitExecutable.Resolve(Path.Combine(inner, "src")));
    }

    [Fact]
    public void T2_AGitFileMarksARepositoryRootLikeAGitDirectory()
    {
        string worktree = Path.Combine(_base, "worktree");
        _ = Directory.CreateDirectory(Path.Combine(worktree, "src"));
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: ../elsewhere/.git/worktrees/w\n");
        _ = PlantGit(Path.Combine(worktree, "bin"));
        string outsideGit = PlantOutsideGit();
        ProcessStateScope.SetPath(Path.Combine(worktree, "bin"), ToolsDirectory);

        Assert.Equal(outsideGit, GitExecutable.Resolve(Path.Combine(worktree, "src")));
    }

    [Fact]
    public void T3_AnEntryThatIsALinkIntoTheRepositoryIsSkipped()
    {
        SkipWithoutSymbolicLinks();
        string repository = CreateRepository("repo");
        string link = CreateLink("link-bin", Path.Combine(repository, "bin"));

        AssertOutsideGitWins(repository, link);
    }

    [Fact]
    public void T3_AnEntryThatIsALinkIntoTheCurrentDirectoryIsSkipped()
    {
        SkipWithoutSymbolicLinks();
        _ = PlantGit(Path.Combine(Outside, "bin"));
        string link = CreateLink("link-bin", Path.Combine(Outside, "bin"));

        AssertOutsideGitWins(start: null, link);
    }

    [Fact]
    public void T4_AMissingPathDirectoryIsPassedOverForTheNextValidOne()
        => AssertOutsideGitWins(Outside, Path.Combine(_base, "missing", "bin"));

    [Fact]
    public void T5_ALinkCycleInTheEntryIsSkippedWithoutThrowing()
    {
        SkipWithoutSymbolicLinks();
        (string loopA, string loopB) = CreateLoop();
        AssertOutsideGitWins(Outside, Path.Combine(loopA, "bin"), loopB);
    }

    [Fact]
    public void T5_ALinkCycleAloneIsNoGit()
    {
        SkipWithoutSymbolicLinks();
        (string loopA, _) = CreateLoop();
        ProcessStateScope.SetPath(Path.Combine(loopA, "bin"));

        Assert.Null(GitExecutable.Resolve(loopA));
    }

    [Fact]
    public void T6_ALinkedSpellingOfTheRootDoesNotLetTheRealSpellingOfItsBinThrough()
    {
        SkipWithoutSymbolicLinks();
        (string repository, string linkedRoot) = CreateLinkedRepository();

        AssertOutsideGitWins(Path.Combine(linkedRoot, "src"), Path.Combine(repository, "bin"));
    }

    [Fact]
    public void T6_TheRealSpellingOfTheRootDoesNotLetALinkedSpellingOfItsBinThrough()
    {
        SkipWithoutSymbolicLinks();
        (string repository, string linkedRoot) = CreateLinkedRepository();

        AssertOutsideGitWins(Path.Combine(repository, "src"), Path.Combine(linkedRoot, "bin"));
    }

    [Fact]
    public void T7_AFilesystemRootAsTheRepositoryRootSkipsEveryEntry()
    {
        string filesystemRoot = Path.GetPathRoot(_base)!;
        Assert.SkipWhen(
            Directory.Exists(Path.Combine(filesystemRoot, ".git")) || File.Exists(Path.Combine(filesystemRoot, ".git")),
            "the filesystem root is a repository");
        _ = PlantOutsideGit();
        ProcessStateScope.SetPath(ToolsDirectory);

        Assert.Null(GitExecutable.Resolve(filesystemRoot));
    }

    [Fact]
    public void T8_EmptyRelativeAndDotEntriesAreSkipped()
    {
        _ = PlantGit(Outside);
        _ = PlantGit(Path.Combine(Outside, "bin"));
        ProcessStateScope.SetPath(string.Empty, "bin", ".", "." + Path.DirectorySeparatorChar + "bin", "..");

        Assert.Null(GitExecutable.Resolve());
    }

    [Fact]
    public void T8_TheCurrentDirectoryAndADirectoryBelowItAreSkippedAsAbsoluteEntries()
    {
        _ = PlantGit(Outside);
        _ = PlantGit(Path.Combine(Outside, "bin"));
        string outsideGit = PlantOutsideGit();
        ProcessStateScope.SetPath(string.Empty, "bin", Outside, Path.Combine(Outside, "bin"), ToolsDirectory);

        Assert.Equal(outsideGit, GitExecutable.Resolve());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void T8_AnEmptyOrUnsetPathIsNoGit(bool unset)
    {
        _ = PlantGit(Outside);
        Environment.SetEnvironmentVariable("PATH", unset ? null : string.Empty);

        Assert.Null(GitExecutable.Resolve(Outside));
    }

    [Fact]
    public void T9_ATrailingSeparatorOnTheEntryGivesTheSameAnswer()
    {
        string repository = CreateRepository("repo");
        string outsideGit = PlantOutsideGit();
        string separator = Path.DirectorySeparatorChar.ToString();
        ProcessStateScope.SetPath(Path.Combine(repository, "bin") + separator, ToolsDirectory + separator);

        Assert.Equal(outsideGit, GitExecutable.Resolve(Path.Combine(repository, "src")));
    }

    [Fact]
    public void T9_ATrailingSeparatorOnTheRepositoryRootGivesTheSameAnswer()
    {
        string repository = CreateRepository("repo");

        AssertOutsideGitWins(repository + Path.DirectorySeparatorChar, Path.Combine(repository, "bin"));
    }

    [Fact]
    public void T10_ADeletedCurrentDirectoryIsNoGitAndNoThrow()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows does not delete the current directory of a process");
        _ = PlantOutsideGit();
        string doomed = Path.Combine(_base, "doomed");
        _ = Directory.CreateDirectory(doomed);
        Directory.SetCurrentDirectory(doomed);
        Directory.Delete(doomed);
        ProcessStateScope.SetPath(ToolsDirectory);

        Assert.Null(GitExecutable.Resolve());
    }

    [Fact]
    public void T10_TheReturnedPathIsBuiltFromTheRealDirectoryOfTheEntry()
    {
        SkipWithoutSymbolicLinks();
        string outsideGit = PlantOutsideGit();
        ProcessStateScope.SetPath(CreateLink("tools-link", ToolsDirectory));

        Assert.Equal(outsideGit, GitExecutable.Resolve(Outside));
    }

    [Fact]
    public void AnEntryWithoutGitIsPassedOver()
    {
        _ = Directory.CreateDirectory(Path.Combine(_base, "empty-bin"));
        AssertOutsideGitWins(Outside, Path.Combine(_base, "empty-bin"));
    }

    // A chain of `count` links, each one through the one before it: n<i> -> n<i-1>/s, with n0 a real directory nested
    // `count` levels deep in `s` directories. Resolving n<count> follows every link of the chain once. The real directory
    // of n<count>/bin is returned.
    private static string LinkName(int index) => "n" + index.ToString(CultureInfo.InvariantCulture);

    private string CreateLinkChain(int count)
    {
        string real = Path.Combine([_base, "n0", .. Enumerable.Repeat("s", count)]);
        _ = Directory.CreateDirectory(real);
        for (int i = 1; i <= count; i++)
        {
            _ = Directory.CreateSymbolicLink(Path.Combine(_base, LinkName(i)), Path.Combine(_base, LinkName(i - 1), "s"));
        }

        return Path.Combine(real, "bin");
    }

    [Fact]
    public void ALinkChainWithinTheLinkBudgetResolvesToItsRealDirectoryQuickly()
    {
        SkipWithoutSymbolicLinks();
        string realBin = CreateLinkChain(20);
        string git = PlantGit(realBin);
        ProcessStateScope.SetPath(Path.Combine(_base, "n20", "bin"));

        Assert.Equal(git, ResolveQuickly(Outside));
    }

    [Fact]
    public void ALinkChainPastTheLinkBudgetIsSkippedQuicklyWithoutThrowing()
    {
        SkipWithoutSymbolicLinks();
        string realBin = CreateLinkChain(45);
        _ = PlantGit(realBin);
        string outsideGit = PlantOutsideGit();
        ProcessStateScope.SetPath(Path.Combine(_base, "n45", "bin"), ToolsDirectory);

        Assert.Equal(outsideGit, ResolveQuickly(Outside));
    }

    [Fact]
    public void ALinkFromADotfilesHomeIntoARepository_LeavesTheHomeBinACandidateAndSkipsTheRepositoryBin()
    {
        SkipWithoutSymbolicLinks();
        string home = CreateRepository("home");
        string repository = CreateRepository("data", "repo");
        _ = Directory.CreateDirectory(Path.Combine(repository, "sub"));
        string linkToSub = Path.Combine(home, "link-to-sub");
        _ = Directory.CreateSymbolicLink(linkToSub, Path.Combine(repository, "sub"));
        ProcessStateScope.SetPath(Path.Combine(repository, "bin"), Path.Combine(home, "bin"));

        Assert.Equal(Path.Combine(home, "bin", GitName), GitExecutable.Resolve(linkToSub));
    }

    [Fact]
    public void OnMacOS_AnEntrySpelledInAnotherCaseIsSkipped()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "a case-insensitive file system by default is a macOS case");
        string repository = CreateRepository("Repo");
        string outsideGit = PlantOutsideGit();
        ProcessStateScope.SetPath(Path.Combine(_base, "REPO", "bin"), ToolsDirectory);

        Assert.Equal(outsideGit, GitExecutable.Resolve(Path.Combine(repository, "src")));
    }
}
