using System.Diagnostics;
using Sy11a.Gate.Affected;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The repository root that owns a directory (#794): <see cref="GitRepositoryRoot.Resolve"/> asks git, started by its full
/// path, for the top level of the work tree, and falls back to the directory itself whenever that answer cannot be had. The
/// tests change the <c>PATH</c>, <c>GIT_DIR</c> and the current directory of the process, and put them back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitRepositoryRootTests : IDisposable
{
    private readonly ProcessStateScope _state = new("GIT_DIR", "GIT_WORK_TREE");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-gitroot-").FullName);

    public GitRepositoryRootTests()
    {
        // Outside every fixture: the resolver skips PATH entries below the current directory.
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        Directory.SetCurrentDirectory(outside);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    // `git init` of a new directory under the base, with no user or system configuration.
    private async Task<string> InitRepositoryAsync(string name)
    {
        string repository = Path.Combine(_base, name);
        _ = Directory.CreateDirectory(repository);
        _ = await GitAsync(repository, "init", "--quiet");
        return repository;
    }

    // One git command in the directory, with no user or system configuration; the output on success.
    private static async Task<string> GitAsync(string workingDirectory, params string[] arguments)
    {
        ProcessStartInfo startInfo = new("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        GitEnvironment.ApplyEnvironment(startInfo, workingDirectory);
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        using Process process = new() { StartInfo = startInfo };
        _ = process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(Token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(Token);
        await process.WaitForExitAsync(Token);
        string output = await stdout;
        Assert.True(process.ExitCode is 0, "git failed: " + await stderr);
        return output;
    }

    private string CreateDirectory(params string[] parts)
    {
        string directory = Path.Combine([_base, .. parts]);
        _ = Directory.CreateDirectory(directory);
        return directory;
    }

    // Git prints the top level with forward slashes on every platform.
    private static string Normalized(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    [Fact]
    public async Task ASubfolderResolvesToTheTopLevelOfItsWorkTreeAsync()
    {
        string repository = await InitRepositoryAsync("repo");
        string subfolder = CreateDirectory("repo", "a", "b");

        Assert.Equal(repository, Normalized(GitRepositoryRoot.Resolve(subfolder)!));
    }

    [Fact]
    public void ADirectoryOutsideAnyRepositoryIsItsOwnRoot()
    {
        string plain = CreateDirectory("plain", "a");

        Assert.Equal(plain, GitRepositoryRoot.Resolve(plain));
    }

    [Fact]
    public void AnEmptyDirectoryArgumentIsReturnedAsItIs()
        => Assert.Equal(string.Empty, GitRepositoryRoot.Resolve(string.Empty));

    [Fact]
    public async Task WithNoGitOnThePath_ResolveFailsClosedWithNullAsync()
    {
        _ = await InitRepositoryAsync("repo");
        string subfolder = CreateDirectory("repo", "a");
        ProcessStateScope.SetPath(PlantedGit.CreateEmptyBin(_base));

        Assert.Null(GitRepositoryRoot.Resolve(subfolder));
    }

    [Fact]
    public async Task AGitInTheRepositoryBinIsNotAsked_ResolveFailsClosedWithNullAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the planted git is a shell script");
        _ = await InitRepositoryAsync("repo");
        string subfolder = CreateDirectory("repo", "a");
        string decoy = CreateDirectory("decoy");
        string bin = CreateDirectory("repo", "bin");
        _ = await PlantedGit.PlantAsync(bin, "#!/bin/sh\nprintf '%s\\n' '" + decoy + "'\n", Token);
        ProcessStateScope.SetPath(bin);
        RootOwnedSeam.Set();

        Assert.Null(GitRepositoryRoot.Resolve(subfolder));
    }

    [Fact]
    public async Task AnInheritedGitDirAndWorkTreeAreIgnoredAsync()
    {
        string repository = await InitRepositoryAsync("repo");
        string other = await InitRepositoryAsync("other");
        string subfolder = CreateDirectory("repo", "a");
        Environment.SetEnvironmentVariable("GIT_DIR", Path.Combine(other, ".git"));
        Environment.SetEnvironmentVariable("GIT_WORK_TREE", other);

        Assert.Equal(repository, Normalized(GitRepositoryRoot.Resolve(subfolder)!));
    }

    // ---- TargetRepositoryRoot.Resolve (#881) ----

    // Makes `link` (below the base) a symbolic link to `target`; Unix only, as creating one needs privileges on Windows.
    private static string Link(string link, string target)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        _ = Directory.CreateSymbolicLink(link, target);
        return link;
    }

    private static TargetRepositoryRootResult Resolve(string targetFullPath)
        => TargetRepositoryRoot.Resolve(targetFullPath, directory => GitRepositoryRoot.ShowToplevel(directory));

    private static string Refusal(TargetRepositoryRootResult result)
    {
        Assert.False(result.TryResolve(out string? root, out string? refusal), "expected a refusal, got the root " + root);
        return refusal;
    }

    private static string Root(TargetRepositoryRootResult result)
    {
        Assert.True(result.TryResolve(out string? root, out string? refusal), "expected a root, got the refusal " + refusal);
        return root;
    }

    [Fact]
    public async Task ADirectoryTargetNamedThroughAFolderLinkInsideTheRepositoryIsRefusedAsync()
    {
        string repository = await InitRepositoryAsync("repo");
        _ = CreateDirectory("repo", "real", "sub");
        string link = Link(Path.Combine(repository, "link"), Path.Combine(repository, "real"));
        string spelled = Path.Combine(link, "sub");

        string refusal = Refusal(Resolve(spelled));

        Assert.Contains("folder link", refusal, StringComparison.Ordinal);
        Assert.Contains(link, refusal, StringComparison.Ordinal);
        Assert.Contains(spelled, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileTargetNamedThroughAFolderLinkInsideTheRepositoryIsRefusedAsync()
    {
        string repository = await InitRepositoryAsync("repo");
        string real = CreateDirectory("repo", "real");
        await File.WriteAllTextAsync(Path.Combine(real, "App.slnx"), "<Solution />", Token);
        string link = Link(Path.Combine(repository, "link"), real);
        string spelled = Path.Combine(link, "App.slnx");

        string refusal = Refusal(Resolve(spelled));

        Assert.Contains(link, refusal, StringComparison.Ordinal);
        Assert.Contains(spelled, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADirectoryTargetThatIsItselfAFolderLinkInsideTheRepositoryIsRefusedAsync()
    {
        string repository = await InitRepositoryAsync("repo");
        string real = CreateDirectory("repo", "real");
        string link = Link(Path.Combine(repository, "link"), real);

        Assert.Contains(link, Refusal(Resolve(link)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATargetNamedByItsRealPathResolvesToTheRepositoryRootAsync()
    {
        string repository = await InitRepositoryAsync("repo");
        string sub = CreateDirectory("repo", "real", "sub");

        Assert.Equal(repository, Normalized(Root(Resolve(sub))));
    }

    [Fact]
    public async Task AFolderLinkAboveTheRepositoryRootIsAllowedAsync()
    {
        string repository = await InitRepositoryAsync(Path.Combine("outer", "repo"));
        _ = CreateDirectory("outer", "repo", "a", "b");
        string alias = Link(Path.Combine(_base, "alias"), Path.Combine(_base, "outer"));
        string spelled = Path.Combine(alias, "repo", "a", "b");

        string root = Root(Resolve(spelled));

        Assert.Equal(repository, Normalized(root));
    }

    [Fact]
    public async Task AFileTargetBelowAFolderLinkAboveTheRepositoryRootIsAllowedAsync()
    {
        string repository = await InitRepositoryAsync(Path.Combine("outer", "repo"));
        await File.WriteAllTextAsync(Path.Combine(repository, "App.slnx"), "<Solution />", Token);
        string alias = Link(Path.Combine(_base, "alias"), Path.Combine(_base, "outer"));

        string root = Root(Resolve(Path.Combine(alias, "repo", "App.slnx")));

        Assert.Equal(repository, Normalized(root));
    }

    [Fact]
    public async Task AWorktreeWhoseGitEntryIsAGitfileIsItsOwnRootAsync()
    {
        string main = await InitRepositoryAsync("main");
        _ = await GitAsync(main, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "--allow-empty", "--quiet", "-m", "first");
        string worktree = Path.Combine(_base, "wt");
        _ = await GitAsync(main, "worktree", "add", "--quiet", "--detach", worktree);
        Assert.True(File.Exists(Path.Combine(worktree, ".git")), "the worktree's .git must be a gitfile");
        string sub = CreateDirectory("wt", "a", "b");

        Assert.Equal(worktree, Normalized(Root(Resolve(sub))));
    }

    [Fact]
    public async Task AGitEntryThatIsALinkIsSkippedAndTheSearchContinuesUpwardAsync()
    {
        string outer = await InitRepositoryAsync("outer");
        string inner = CreateDirectory("outer", "inner");
        _ = Link(Path.Combine(inner, ".git"), Path.Combine(outer, ".git"));
        string sub = CreateDirectory("outer", "inner", "sub");

        Assert.Equal(outer, Normalized(Root(Resolve(sub))));
    }

    [Fact]
    public async Task AGitToplevelThatIsNotTheSpelledRootIsRefusedAsync()
    {
        string repository = await InitRepositoryAsync("repo");
        string elsewhere = CreateDirectory("elsewhere");
        _ = await GitAsync(repository, "config", "core.worktree", elsewhere);
        string sub = CreateDirectory("repo", "a");

        string refusal = Refusal(Resolve(sub));

        Assert.Contains("does not match", refusal, StringComparison.Ordinal);
        Assert.Contains(elsewhere, refusal, StringComparison.Ordinal);
        Assert.Contains(repository, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void ADirectoryTargetOutsideAnyRepositoryIsItsOwnRoot()
    {
        string plain = CreateDirectory("plain", "a");

        Assert.Equal(plain, Root(Resolve(plain)));
    }

    [Fact]
    public async Task AFileTargetOutsideAnyRepositoryHasItsDirectoryAsRootAsync()
    {
        string plain = CreateDirectory("plain");
        string file = Path.Combine(plain, "App.slnx");
        await File.WriteAllTextAsync(file, "<Solution />", Token);

        Assert.Equal(plain, Root(Resolve(file)));
    }

    [Fact]
    public void AnEmptyTargetIsRefused()
        => Assert.Contains("empty", Refusal(Resolve(string.Empty)), StringComparison.Ordinal);

    // A checkout `repo` holding `link`, a folder link to `elsewhere`, a separate repository.
    private async Task<(string Link, string Elsewhere)> PlantLinkToOtherRepositoryAsync()
    {
        string repository = await InitRepositoryAsync("repo");
        string elsewhere = await InitRepositoryAsync("elsewhere");
        _ = CreateDirectory("elsewhere", "sub");
        return (Link(Path.Combine(repository, "link"), elsewhere), elsewhere);
    }

    [Fact]
    public async Task ADirectoryTargetThatIsAFolderLinkToAnotherRepositoryIsRefusedAsync()
    {
        (string link, _) = await PlantLinkToOtherRepositoryAsync();

        Assert.Contains(link, Refusal(Resolve(link)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileTargetBelowAFolderLinkToAnotherRepositoryIsRefusedAsync()
    {
        (string link, string elsewhere) = await PlantLinkToOtherRepositoryAsync();
        await File.WriteAllTextAsync(Path.Combine(elsewhere, "x.slnx"), "<Solution />", Token);

        Assert.Contains(link, Refusal(Resolve(Path.Combine(link, "x.slnx"))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADirectoryTargetBelowAFolderLinkToAnotherRepositoryIsRefusedAsync()
    {
        (string link, _) = await PlantLinkToOtherRepositoryAsync();

        Assert.Contains(link, Refusal(Resolve(Path.Combine(link, "sub"))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASymlinkedCheckoutNotInsideAnotherCheckoutIsAllowedAsync()
    {
        string real = await InitRepositoryAsync("realrepo");
        _ = CreateDirectory("realrepo", "sub");
        string alias = Link(Path.Combine(_base, "alias"), real);

        string root = Root(Resolve(Path.Combine(alias, "sub")));

        Assert.Equal(real, Normalized(root));
    }

    [Fact]
    public void TheFallbackRootOfADirectoryTargetOutsideAnyRepositoryHasNoTrailingSeparator()
    {
        string plain = CreateDirectory("plain", "a");

        string root = Root(Resolve(plain + Path.DirectorySeparatorChar));

        Assert.Equal(plain, root);
    }

    [Fact]
    public void AToplevelFromTheProbeThatIsNotTheSpelledRootIsRefusedWithAStub()
    {
        string repository = PlantedGit.CreateRepository(_base);
        string elsewhere = CreateDirectory("elsewhere");
        string sub = CreateDirectory("repo", "a");

        string refusal = Refusal(TargetRepositoryRoot.Resolve(sub, _ => GitProbeResult.Toplevel(elsewhere)));

        Assert.Contains("does not match", refusal, StringComparison.Ordinal);
        Assert.Contains(elsewhere, refusal, StringComparison.Ordinal);
        Assert.Contains(repository, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void AProbeThatFindsNoRepositoryKeepsTheSpelledRoot()
    {
        string repository = PlantedGit.CreateRepository(_base);
        string sub = CreateDirectory("repo", "a");

        Assert.Equal(repository, Normalized(Root(TargetRepositoryRoot.Resolve(sub, _ => GitProbeResult.NoRepository()))));
    }

    [Fact]
    public void AProbeThatRefusesRefusesTheTargetInsteadOfFallingBackToTheSpelledRoot()
    {
        _ = PlantedGit.CreateRepository(_base);
        string sub = CreateDirectory("repo", "a");

        string refusal = Refusal(TargetRepositoryRoot.Resolve(sub, _ => GitProbeResult.Refused("git is not trusted here")));

        Assert.Contains("cannot be verified", refusal, StringComparison.Ordinal);
        Assert.Contains("git is not trusted here", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void AProbeThatRefusesWithoutATextStillRefuses()
    {
        _ = PlantedGit.CreateRepository(_base);
        string sub = CreateDirectory("repo", "a");

        string refusal = Refusal(TargetRepositoryRoot.Resolve(sub, _ => GitProbeResult.Refused(string.Empty)));

        Assert.Contains("cannot be verified", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGitThatExitsWithASilentFailureMakesResolveFailClosedWithNullAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the planted git is a shell script");
        string bin = CreateDirectory("failbin2");
        _ = await PlantedGit.PlantAsync(bin, "#!/bin/sh\nexit 1\n", Token);
        ProcessStateScope.SetPath(bin);
        RootOwnedSeam.Set();
        string plain = CreateDirectory("plain2");

        Assert.Null(GitRepositoryRoot.Resolve(plain));
    }

    [Fact]
    public void AProbeThatAnswersNothingRefusesTheTargetInsteadOfFallingBackToTheSpelledRoot()
    {
        _ = PlantedGit.CreateRepository(_base);
        string sub = CreateDirectory("repo", "a");

        string refusal = Refusal(TargetRepositoryRoot.Resolve(sub, _ => null!));

        Assert.Contains("the git probe gave no answer", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGitThatExitsWithASilentFailureIsRefusedInTheGatesOwnWordsAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the planted git is a shell script");
        string bin = CreateDirectory("failbin");
        string marker = Path.Combine(_base, "fail-started");
        _ = await PlantedGit.PlantAsync(bin, "#!/bin/sh\n: > '" + marker + "'\nexit 1\n", Token);
        ProcessStateScope.SetPath(bin);
        RootOwnedSeam.Set();

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.Equal("git failed the repository-root probe without saying why", probe.Refusal);
        Assert.True(File.Exists(marker), "the planted git was not started");
    }

    [Fact]
    public async Task AGitThatPrintsNothingYieldsNoRepositoryAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the planted git is a shell script");
        string bin = CreateDirectory("quietbin");
        _ = await PlantedGit.PlantAsync(bin, "#!/bin/sh\nexit 0\n", Token);
        ProcessStateScope.SetPath(bin);
        RootOwnedSeam.Set();

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.Null(probe.Refusal);
    }

    [Fact]
    public async Task AGitThatCannotBeStartedIsRefusedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the unix file mode decides");
        string bin = CreateDirectory("brokenbin");
        await File.WriteAllTextAsync(Path.Combine(bin, "git"), "not a program\n", Token);
        ProcessStateScope.SetPath(bin);
        RootOwnedSeam.Set();

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.Equal("git could not be started", probe.Refusal);
    }

    [Fact]
    public async Task AGitThatDoesNotAnswerInTimeIsKilledAndRefusedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the planted git is a shell script");
        string bin = CreateDirectory("slowbin");
        string marker = Path.Combine(_base, "slow-started");
        _ = await PlantedGit.PlantAsync(bin, "#!/bin/sh\n: > '" + marker + "'\nexec /usr/bin/sleep 60\n", Token);
        ProcessStateScope.SetPath(bin);
        RootOwnedSeam.Set();

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.Contains("did not answer", probe.Refusal, StringComparison.Ordinal);
        Assert.True(File.Exists(marker), "the planted git was not started");
    }

    // Opus batch 92985711 minor 4: the case rule of a repository's paths is the repository's own core.ignorecase, read
    // once per root through the probe's one-shot run, and not the running OS's: only a true value folds the case of two
    // spellings, through PathHelper's comparer and comparison of the root alike; `false` and an unset key keep Ordinal.
    // Opus fix f1f2: the value is read as git's bool, so yes, on and 1 are true as git itself reads them.
    [Theory]
    [InlineData("true", true)]
    [InlineData("yes", true)]
    [InlineData("on", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData(null, false)]
    public async Task ThePathCaseRule_IsTheRepositorysCoreIgnoreCaseAsync(string? ignoreCase, bool folds)
    {
        string repository = await IgnoreCaseRepositoryAsync(ignoreCase);

        StringComparer comparer = PathHelper.PathCaseComparerFor(repository);

        Assert.Equal(folds ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal, PathHelper.PathCaseComparisonFor(repository));
        Assert.Equal((folds, true, false), (comparer.Equals("A.props", "a.props"), comparer.Equals("a.props", "a.props"), comparer.Equals("a.props", "a.prop")));
    }

    // Under a repository that folds case, two spellings of one path collapse fail closed into one whole-file entry of the
    // changed lines (the gitlink flag included); under one that does not, they stay two entries.
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData(null, false)]
    public async Task ChangedLines_CollapseCaseVariantKeys_OnlyWhereTheRepositoryFoldsCaseAsync(string? ignoreCase, bool folds)
    {
        string repository = await IgnoreCaseRepositoryAsync(ignoreCase);
        Dictionary<string, ChangedFileLines> files = new(StringComparer.Ordinal)
        {
            ["Eng/Tier.props"] = new(WholeFile: false, [new ChangedLineRange(2, 2)]),
            ["eng/tier.props"] = new(WholeFile: false, [new ChangedLineRange(9, 9)]) { IsGitlink = true },
        };

        ChangedLines lines = new(files, repository);

        Assert.Equal(
            (folds ? 1 : 2, folds, folds, true),
            (lines.Files.Count, lines.IsWholeFile("ENG/TIER.PROPS"), lines.IsUnderChangedGitlink("ENG/tier.props/x"), lines.IsUnderChangedGitlink("eng/tier.props/x")));
    }

    // Opus fix f1f2: a probe that failed (here: the root is not on the disk yet, so no git starts in it) answers Ordinal
    // for that call only and is asked again - the root that later becomes a case-folding repository folds.
    [Fact]
    public async Task AFailedPathCaseProbe_IsNotKept_TheRootIsAskedAgainAsync()
    {
        string later = Path.Combine(_base, "later");

        StringComparison before = PathHelper.PathCaseComparisonFor(later);
        _ = await GitAsync(await InitRepositoryAsync("later"), "config", "core.ignorecase", "true");

        Assert.Equal((StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase), (before, PathHelper.PathCaseComparisonFor(later)));
    }

    // Opus fix f1f2: the rule is kept per root, not per spelling - the root with a trailing separator, without it and
    // spelled relative to the current directory share the one answer git gave first, even after the setting changed.
    [Fact]
    public async Task TwoSpellingsOfOneRoot_ShareThePathCaseRuleAsync()
    {
        string repository = await IgnoreCaseRepositoryAsync("true");
        StringComparison first = PathHelper.PathCaseComparisonFor(repository + Path.DirectorySeparatorChar);
        _ = await GitAsync(repository, "config", "core.ignorecase", "false");

        string relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), repository);

        Assert.Equal(
            (StringComparison.OrdinalIgnoreCase, StringComparison.OrdinalIgnoreCase, StringComparison.OrdinalIgnoreCase),
            (first, PathHelper.PathCaseComparisonFor(repository), PathHelper.PathCaseComparisonFor(relative)));
    }

    // A directory that is no repository has the case-sensitive rule: git answers no core.ignorecase there.
    [Fact]
    public void ThePathCaseRule_OfADirectoryThatIsNoRepository_IsOrdinal()
        => Assert.Equal(StringComparison.Ordinal, PathHelper.PathCaseComparisonFor(CreateDirectory("no-repository")));

    // A new repository whose core.ignorecase is the value, or unset when the value is null (git init on a case-sensitive
    // file system writes no key). Each is a root of its own: the rule is read once per root and kept for the process.
    private async Task<string> IgnoreCaseRepositoryAsync(string? ignoreCase)
    {
        string repository = await InitRepositoryAsync("ignorecase-" + (ignoreCase ?? "unset"));
        if (ignoreCase is not null)
        {
            _ = await GitAsync(repository, "config", "core.ignorecase", ignoreCase);
        }

        return repository;
    }
}
