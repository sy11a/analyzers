using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1441: both tool sandboxes of sy11a-arch close the repository's git state. A <c>.git</c> directory is bound read-only and
/// pinned with the repository; a linked worktree's <c>.git</c> file, the common git directory its git directory names (and the
/// git directory itself when the common one does not hold it) are bound read-only and pinned. A <c>.git</c> that is a link, a
/// FIFO or a file that is not git's pointer, a git directory reached through a link, missing, or one that is or contains the
/// repository are refused. With no <c>.git</c> anywhere, every level up to <c>/</c> gets absence pins of its <c>.git</c> and
/// <c>HEAD</c>, so a <c>.git</c> planted in the repository fails the comparison after the sandbox; a <c>HEAD</c> already in the
/// repository is refused at plan time. The pointer files are written in git's own format.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolGitStatePlanTests : IDisposable
{
    private readonly ToolPlanFixture _fixture = new("sy11a-tool-git-state-");

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string GitEntry => Path.Combine(_fixture.Repository, ".git");

    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AGitDirectory_IsBoundReadOnly_AndPinnedWithTheRepository(string plan)
    {
        string git = Directory.CreateDirectory(GitEntry).FullName;

        BuildSandbox sandbox = _fixture.Plan(plan);

        ToolPlanFixture.AssertReadOnly(sandbox, git);
        _ = ToolPlanFixture.PinsOf(sandbox, _fixture.Repository, git);
    }

    // A linked worktree as `git worktree add` writes it: `<repo>/.git` holds `gitdir: <main>/.git/worktrees/wt`, and that git
    // directory's `commondir` holds `../..`. The git directory lies inside the common one, whose bind covers it.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ALinkedWorktree_BindsItsPointerFileAndTheCommonDirectoryReadOnly_AndPinsThem(string plan)
    {
        (string common, string gitDirectory) = PlantLinkedWorktree();

        BuildSandbox sandbox = _fixture.Plan(plan);

        ToolPlanFixture.AssertReadOnly(sandbox, GitEntry, common);
        Assert.DoesNotContain(gitDirectory, sandbox.ReadOnlyPaths, StringComparer.Ordinal);
        _ = ToolPlanFixture.PinsOf(sandbox, _fixture.Repository, common);
    }

    // The layout `git worktree add` writes, its common git directory at `commonRelative` under the fixture root (by default
    // main/.git); answers the common directory and the worktree's git directory.
    // `repository` defaults to the fixture's repository.
    private (string Common, string GitDirectory) PlantLinkedWorktree(string? commonRelative = null, string? repository = null)
    {
        string common = _fixture.Folder(commonRelative ?? Path.Combine("main", ".git"));
        string gitDirectory = _fixture.Folder(Path.Combine(common, "worktrees", "wt"));
        File.WriteAllText(Path.Combine(gitDirectory, "commondir"), "../..\n");
        File.WriteAllText(Path.Combine(repository ?? _fixture.Repository, ".git"), $"gitdir: {gitDirectory}\n");
        return (common, gitDirectory);
    }

    // The worktree's `.git` pointer file is pinned as a file: a pointer replaced by a new file at its name (another inode, the
    // same text) or by a directory fails the comparison after the sandbox.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "rewritten")]
    [InlineData(ToolPlanFixture.Load, "rewritten")]
    [InlineData(ToolPlanFixture.Restore, "directory")]
    public void ALinkedWorktreesPointerFile_IsPinned_AndAReplacedPointerFailsThePin(string plan, string replacement)
    {
        _ = PlantLinkedWorktree();

        BuildSandbox sandbox = _fixture.Plan(plan);

        IReadOnlyList<SandboxRootPin> pins = ToolPlanFixture.PinsOf(sandbox, GitEntry);
        string pointer = File.ReadAllText(GitEntry);
        if (replacement is "directory")
        {
            File.Delete(GitEntry);
            _ = Directory.CreateDirectory(GitEntry);
        }
        else
        {
            // Written beside it first, so the new file cannot reuse the old one's inode.
            File.WriteAllText(GitEntry + ".new", pointer);
            File.Move(GitEntry + ".new", GitEntry, overwrite: true);
        }

        Assert.Contains(GitEntry, ToolPlanFixture.PinRefusal(pins).Message, StringComparison.Ordinal);
    }

    // A `.git` directory one or two levels above the repository: the repository and every directory up to the one holding the
    // `.git` are pinned, so the owner moved away with the repository carried into a new owner beside a planted `.git` (the
    // repository keeps its inode) fails the comparison after the sandbox.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, 1)]
    [InlineData(ToolPlanFixture.Load, 1)]
    [InlineData(ToolPlanFixture.Restore, 2)]
    [InlineData(ToolPlanFixture.Load, 2)]
    public void AGitDirectoryAboveTheRepository_PinsEveryDirectoryUpToIt_AndAReplantedOwnerFailsThePin(string plan, int depth)
    {
        string owner = _fixture.Folder("p");
        string carried = depth is 1 ? "repo" : "q";
        string repository = _fixture.Folder(depth is 1 ? Path.Combine("p", "repo") : Path.Combine("p", "q", "repo"));
        _ = Directory.CreateDirectory(Path.Combine(owner, ".git"));

        BuildSandbox sandbox = _fixture.Plan(plan, repository: repository);

        string[] chain = depth is 1 ? [repository, owner] : [repository, Path.Combine(owner, "q"), owner];
        IReadOnlyList<SandboxRootPin> pins = ToolPlanFixture.PinsOf(sandbox, [.. chain, Path.Combine(owner, ".git")]);

        Directory.Move(owner, owner + ".old");
        _ = Directory.CreateDirectory(owner);
        Directory.Move(Path.Combine(owner + ".old", carried), Path.Combine(owner, carried));
        _ = Directory.CreateDirectory(Path.Combine(owner, ".git"));

        _ = ToolPlanFixture.PinRefusal(pins);
    }

    // A git directory outside its common directory (an absolute `commondir`): both are bound read-only and pinned.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AGitDirectoryOutsideItsCommonDirectory_IsBoundAndPinnedToo(string plan)
    {
        string common = _fixture.Folder(Path.Combine("main", ".git"));
        string gitDirectory = _fixture.Folder("worktree-gitdir");
        File.WriteAllText(Path.Combine(gitDirectory, "commondir"), common + "\n");
        File.WriteAllText(GitEntry, $"gitdir: {gitDirectory}\n");

        BuildSandbox sandbox = _fixture.Plan(plan);

        ToolPlanFixture.AssertReadOnly(sandbox, GitEntry, common, gitDirectory);
        _ = ToolPlanFixture.PinsOf(sandbox, common, gitDirectory);
    }

    // A `.git` the gate cannot close: a link, a FIFO, a file without git's pointer (empty, another prefix, too long, a NUL), a
    // git directory that is missing or reached through a link, and one that is or contains the repository.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "link", "is a link")]
    [InlineData(ToolPlanFixture.Load, "link", "is a link")]
    [InlineData(ToolPlanFixture.Restore, "fifo", "is a FIFO")]
    [InlineData(ToolPlanFixture.Load, "fifo", "is a FIFO")]
    [InlineData(ToolPlanFixture.Restore, "no prefix", "does not hold git's `gitdir: <path>` pointer")]
    [InlineData(ToolPlanFixture.Load, "no prefix", "does not hold git's `gitdir: <path>` pointer")]
    [InlineData(ToolPlanFixture.Restore, "empty", "does not hold git's `gitdir: <path>` pointer")]
    [InlineData(ToolPlanFixture.Restore, "too long", "is longer than 4096 bytes")]
    [InlineData(ToolPlanFixture.Restore, "nul", "holds a control character after its trailing line ends")]
    [InlineData(ToolPlanFixture.Restore, "missing gitdir", "worktree-gitdir")]
    [InlineData(ToolPlanFixture.Load, "missing gitdir", "worktree-gitdir")]
    [InlineData(ToolPlanFixture.Restore, "gitdir through a link", "not to its own spelling")]
    [InlineData(ToolPlanFixture.Load, "gitdir through a link", "not to its own spelling")]
    [InlineData(ToolPlanFixture.Restore, "gitdir is the repository", "is or contains the repository")]
    [InlineData(ToolPlanFixture.Load, "gitdir is the repository", "is or contains the repository")]
    [InlineData(ToolPlanFixture.Restore, "gitdir contains the repository", "is or contains the repository")]
    [InlineData(ToolPlanFixture.Load, "gitdir contains the repository", "is or contains the repository")]
    public async Task AGitStateTheGateCannotClose_IsRefusedAsync(string plan, string planted, string expected)
    {
        await PlantAsync(planted);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan));

        Assert.Contains(expected, refusal.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_fixture.HostRoot), "a refused plan created the host packages root");
    }

    private async Task PlantAsync(string planted)
    {
        if (planted is "link")
        {
            _ = File.CreateSymbolicLink(GitEntry, _fixture.Folder(Path.Combine("main", ".git")));
            return;
        }

        if (planted is "fifo")
        {
            await ToolPlanFixture.MakeFifoAsync(GitEntry, Token);
            return;
        }

        string pointer = planted switch
        {
            "no prefix" => "ref: refs/heads/master\n",
            "empty" => string.Empty,
            "too long" => "gitdir: /" + new string('a', 5000) + "\n",
            "nul" => "gitdir: /a\0b\n",
            "missing gitdir" => $"gitdir: {Path.Combine(_fixture.Root, "worktree-gitdir")}\n",
            "gitdir through a link" => $"gitdir: {_fixture.Link("gitdir-link", _fixture.Folder("worktree-gitdir"))}\n",
            "gitdir is the repository" => $"gitdir: {_fixture.Repository}\n",
            _ => $"gitdir: {_fixture.Root}\n",
        };
        await File.WriteAllTextAsync(GitEntry, pointer, Token);
    }

    // With no `.git` anywhere above the repository, every level from the repository up to `/` gets absence pins of its `.git`
    // and its `HEAD`; a `.git` planted in the repository afterwards - a directory, a pointer file, a dangling link - fails the
    // comparison after the sandbox, naming #1441.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "directory")]
    [InlineData(ToolPlanFixture.Load, "directory")]
    [InlineData(ToolPlanFixture.Restore, "file")]
    [InlineData(ToolPlanFixture.Load, "dangling link")]
    public void WithNoGitAnywhere_EveryLevelIsPinnedAbsent_AndAPlantedGitFailsThePin(string plan, string planted)
    {
        List<string> levels = SkipUnlessOutsideGit(_fixture.Repository);

        BuildSandbox sandbox = _fixture.Plan(plan);

        IReadOnlyList<SandboxRootPin> pins = ToolPlanFixture.PinsOf(sandbox, [.. levels.SelectMany(level => (string[])[Path.Join(level, ".git"), Path.Join(level, "HEAD")])]);

        ToolPlanFixture.PlantEntry(GitEntry, planted, _fixture.Folder("planted-gitdir"));

        BuildSandboxException refusal = ToolPlanFixture.PinRefusal(pins);
        Assert.Contains(GitEntry, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("#1441", refusal.Message, StringComparison.Ordinal);
    }

    // A HEAD already in a repository with no `.git` is half a bare repository the sandboxed code could complete: refused at plan
    // time, before anything is created.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AHeadInARepositoryWithNoGit_IsRefused(string plan)
    {
        string head = Path.Combine(_fixture.Repository, "HEAD");
        File.WriteAllText(head, "ref: refs/heads/master\n");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan));

        Assert.StartsWith($"{head} exists where the repository {_fixture.Repository} has no `.git`", refusal.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_fixture.HostRoot), "a refused plan created the host packages root");
    }

    // The levels git's discovery walks from `repository`; the row skips when one of them holds a `.git` or a HEAD.
    private static List<string> SkipUnlessOutsideGit(string repository)
    {
        List<string> levels = [.. ToolPlanFixture.SelfAndAncestors(repository)];
        Assert.SkipWhen(
            levels.Exists(level => Path.Exists(Path.Combine(level, ".git")) || Path.Exists(Path.Combine(level, "HEAD"))),
            "the temp folder lies inside a git checkout or under a HEAD: the fixture repository is not outside git");
        return levels;
    }

    // M1: git searches the repository's real path, so a repository spelled through a link is refused naming it.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ARepositorySpelledThroughALink_IsRefused(string plan)
    {
        string real = _fixture.Folder(Path.Combine("real", "repo"));
        string repository = Path.Combine(_fixture.Link("link", Path.Combine(_fixture.Root, "real")), "repo");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan, repository: repository));

        Assert.StartsWith($"the repository {repository} resolves to {real}, not to its own spelling; ", refusal.Message, StringComparison.Ordinal);
    }

    // M1: with no `.git` anywhere, a level of the walk renamed away and replaced by a link to its new place (beside a planted
    // `.git`, so git's real-path search would find it) keeps every followed identity, and fails its lstat pin.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AWalkLevelReplacedByALink_FailsItsPin(string plan)
    {
        (string level, string repository) = RepositoryUnder("w");
        _ = SkipUnlessOutsideGit(repository);

        IReadOnlyList<SandboxRootPin> pins = PinsOfPlan(plan, repository, level, repository);

        ReplaceByALink(level, "z");
        _ = Directory.CreateDirectory(Path.Combine(_fixture.Root, "z", ".git"));
        Assert.Contains(level, ToolPlanFixture.PinRefusal(pins).Message, StringComparison.Ordinal);
    }

    // M1: a directory above a linked worktree's common git directory, renamed away and replaced by a link to its new place,
    // fails its lstat pin.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ADirectoryAboveTheCommonGitDirectoryReplacedByALink_FailsItsPin(string plan)
    {
        (string common, _) = PlantLinkedWorktree(Path.Combine("c", "common"));
        string above = Path.Combine(_fixture.Root, "c");

        IReadOnlyList<SandboxRootPin> pins = ToolPlanFixture.PinsOf(_fixture.Plan(plan), common, above);

        Directory.Move(above, above + "-moved");
        _ = Directory.CreateSymbolicLink(above, above + "-moved");
        Assert.Contains(above, ToolPlanFixture.PinRefusal(pins).Message, StringComparison.Ordinal);
    }

    // A `.git` directory with a `commondir` file of its own is followed as git follows it: the common directory it names is bound
    // read-only and pinned beside the `.git`; a `commondir` that is a link, or empty, is refused.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void AGitDirectoryWithACommonDirFile_BindsAndPinsTheCommonDirectoryToo(string plan)
    {
        string git = Directory.CreateDirectory(GitEntry).FullName;
        string common = _fixture.Folder("common");
        File.WriteAllText(Path.Combine(git, "commondir"), common + "\n");

        BuildSandbox sandbox = _fixture.Plan(plan);

        ToolPlanFixture.AssertReadOnly(sandbox, git, common);
        _ = ToolPlanFixture.PinsOf(sandbox, git, common);
    }

    [Theory]
    [InlineData(ToolPlanFixture.Restore, "link", "is not a regular file the gate can read")]
    [InlineData(ToolPlanFixture.Load, "link", "is not a regular file the gate can read")]
    [InlineData(ToolPlanFixture.Restore, "empty", "is empty")]
    [InlineData(ToolPlanFixture.Load, "empty", "is empty")]
    public void AGitDirectoryWithACommonDirFileTheGateCannotRead_IsRefused(string plan, string shape, string expected)
    {
        string commonFile = Path.Combine(Directory.CreateDirectory(GitEntry).FullName, "commondir");
        if (shape is "link")
        {
            string target = Path.Combine(_fixture.Root, "commondir-target");
            File.WriteAllText(target, _fixture.Folder("common") + "\n");
            _ = File.CreateSymbolicLink(commonFile, target);
        }
        else
        {
            File.WriteAllText(commonFile, string.Empty);
        }

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan));

        Assert.StartsWith($"the git directory's commondir {commonFile} ", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(expected, refusal.Message, StringComparison.Ordinal);
    }

    // M1: in a checkout (the `.git` directory in the repository), a parent of the repository renamed away and replaced by a link
    // to its new place keeps every followed identity - the repository and its `.git` are the same inodes - and fails its lstat
    // pin.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ACheckoutsParentReplacedByALink_FailsItsPin(string plan)
    {
        (string parent, string repository) = RepositoryUnder("p");
        _ = Directory.CreateDirectory(Path.Combine(repository, ".git"));

        IReadOnlyList<SandboxRootPin> pins = PinsOfPlan(plan, repository, repository, parent);

        ReplaceByALink(parent, "aside");
        AssertNoLongerThePinnedDirectory(pins, parent);
    }

    // A repository at `<parent>/repo` under the fixture root; answers the parent and the repository.
    private (string Parent, string Repository) RepositoryUnder(string parent) => (_fixture.Folder(parent), _fixture.Folder(Path.Combine(parent, "repo")));

    // The pins of a plan of `repository`, each of `expected` among them.
    private IReadOnlyList<SandboxRootPin> PinsOfPlan(string plan, string repository, params string[] expected) =>
        ToolPlanFixture.PinsOf(_fixture.Plan(plan, repository: repository), expected);

    // Renames `level` into the fixture folder `aside` and leaves a link to its new place at its name.
    private void ReplaceByALink(string level, string aside)
    {
        string moved = Path.Combine(_fixture.Folder(aside), Path.GetFileName(level));
        Directory.Move(level, moved);
        _ = Directory.CreateSymbolicLink(level, moved);
    }

    // The comparison after the sandbox refuses `pins`, naming `level` as no longer the directory the plan pinned.
    private static void AssertNoLongerThePinnedDirectory(IReadOnlyList<SandboxRootPin> pins, string level)
    {
        BuildSandboxException refusal = ToolPlanFixture.PinRefusal(pins);
        Assert.Contains($"{level} is no longer the directory the plan pinned ({SandboxRootPin.AfterExit})", refusal.Message, StringComparison.Ordinal);
    }

    // M1': a nested submodule's `.git` file names its git directory relative to the submodule (`../../.git/modules/m/sub`), so
    // a middle level between the submodule and the superproject (`super/m`), renamed away and replaced by a link to its new
    // place, would move what git resolves; the repository, its pointer and its git directory keep their identities, and that
    // level's lstat pin refuses it.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ANestedSubmodulesMiddleLevelReplacedByALink_FailsItsPin(string plan)
    {
        string middle = _fixture.Folder(Path.Combine("super", "m"));
        string repository = _fixture.Folder(Path.Combine("super", "m", "sub"));
        string gitDirectory = _fixture.Folder(Path.Combine("super", ".git", "modules", "m", "sub"));
        string pointer = Path.Combine(repository, ".git");
        File.WriteAllText(pointer, "gitdir: ../../.git/modules/m/sub\n");

        BuildSandbox sandbox = _fixture.Plan(plan, repository: repository);

        ToolPlanFixture.AssertReadOnly(sandbox, pointer, gitDirectory);
        IReadOnlyList<SandboxRootPin> pins = ToolPlanFixture.PinsOf(sandbox, repository, pointer, gitDirectory, middle);
        ReplaceByALink(middle, "aside");
        AssertNoLongerThePinnedDirectory(pins, middle);
    }

    // M1': a linked worktree whose common git directory lies beside, not above, the repository: every directory from the
    // repository up to `/` gets exactly one unlinked directory pin, and no directory is pinned unlinked twice.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void EveryParentOfTheRepository_IsPinnedUnlinkedOnce(string plan)
    {
        string repository = _fixture.Folder(Path.Combine("x", "y", "repo"));
        _ = PlantLinkedWorktree(repository: repository);

        IReadOnlyList<SandboxRootPin> pins = PinsOfPlan(plan, repository);

        List<SandboxRootPin> unlinked = [.. pins.Where(pin => pin is { Unlinked: true, File: false, Absent: false })];
        Assert.All(ToolPlanFixture.SelfAndAncestors(repository), level => _ = Assert.Single(unlinked, pin => string.Equals(pin.Path, level, StringComparison.Ordinal)));
        Assert.Equal(unlinked.Count, unlinked.Select(pin => pin.Path).Distinct(StringComparer.Ordinal).Count());
    }

    // M1': the worktree's `.git` pointer file renamed away and replaced by a link to it - the followed identity is the same inode
    // - fails its lstat pin as a file that is no longer the one the plan pinned.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void APointerFileReplacedByALinkToItself_FailsThePin(string plan)
    {
        IReadOnlyList<SandboxRootPin> pins = LinkedWorktreePins(plan);

        File.Move(GitEntry, GitEntry + "-moved");
        _ = File.CreateSymbolicLink(GitEntry, GitEntry + "-moved");
        BuildSandboxException refusal = ToolPlanFixture.PinRefusal(pins);
        Assert.StartsWith($"the repository's git pointer {GitEntry} is no longer the file the plan pinned ({SandboxRootPin.AfterExit}); ", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("#1441", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("#1417", refusal.Message, StringComparison.Ordinal);
    }

    // M1': the worktree's `.git` pointer file rewritten in place to name another git directory keeps its inode, and fails the
    // pin's content check.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void APointerFileRewrittenInPlace_FailsTheContentPin(string plan)
    {
        IReadOnlyList<SandboxRootPin> pins = LinkedWorktreePins(plan);
        string planted = _fixture.Folder("planted-gitdir");

        (uint Mode, ulong Device, ulong Inode)? before = UnixStat.TryLStatIdentity(GitEntry);
        using (FileStream stream = new(GitEntry, FileMode.Truncate, FileAccess.Write))
        {
            stream.Write(Encoding.UTF8.GetBytes($"gitdir: {planted}\n"));
        }

        Assert.Equal(before, UnixStat.TryLStatIdentity(GitEntry));
        BuildSandboxException refusal = ToolPlanFixture.PinRefusal(pins);
        Assert.StartsWith($"the repository's git pointer {GitEntry} no longer holds what the plan read ({SandboxRootPin.AfterExit}); ", refusal.Message, StringComparison.Ordinal);
    }

    // The pins of a plan over the fixture's linked worktree, its `.git` pointer among them.
    private IReadOnlyList<SandboxRootPin> LinkedWorktreePins(string plan)
    {
        _ = PlantLinkedWorktree();
        return ToolPlanFixture.PinsOf(_fixture.Plan(plan), GitEntry);
    }

    // #1441: a `gitdir:` pointer that is not canonical - a `.` or empty segment (a doubled or trailing slash), a `..` after a
    // name, or the bare root - is refused by the rule, not by a missing target: the folders the text resolves to are created
    // first (`{root}` stands for the fixture root; a relative value is relative to the repository).
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "{root}/x/../worktree-gitdir", "x;worktree-gitdir")]
    [InlineData(ToolPlanFixture.Load, "{root}/x/../worktree-gitdir", "x;worktree-gitdir")]
    [InlineData(ToolPlanFixture.Restore, "{root}/./worktree-gitdir", "worktree-gitdir")]
    [InlineData(ToolPlanFixture.Load, "{root}/./worktree-gitdir", "worktree-gitdir")]
    [InlineData(ToolPlanFixture.Restore, "{root}//worktree-gitdir", "worktree-gitdir")]
    [InlineData(ToolPlanFixture.Load, "{root}//worktree-gitdir", "worktree-gitdir")]
    [InlineData(ToolPlanFixture.Restore, "{root}/worktree-gitdir/", "worktree-gitdir")]
    [InlineData(ToolPlanFixture.Load, "{root}/worktree-gitdir/", "worktree-gitdir")]
    [InlineData(ToolPlanFixture.Restore, "x/../wt", "repo/x;repo/wt")]
    [InlineData(ToolPlanFixture.Load, "x/../wt", "repo/x;repo/wt")]
    [InlineData(ToolPlanFixture.Restore, "../a/./b", "a/b")]
    [InlineData(ToolPlanFixture.Load, "../a/./b", "a/b")]
    [InlineData(ToolPlanFixture.Restore, "/", "")]
    [InlineData(ToolPlanFixture.Load, "/", "")]
    public void ANonCanonicalGitDirPointer_IsRefused(string plan, string template, string folders)
    {
        foreach (string folder in folders.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            _ = _fixture.Folder(folder);
        }

        string value = template.Replace("{root}", _fixture.Root, StringComparison.Ordinal);
        File.WriteAllText(GitEntry, $"gitdir: {value}\n");

        AssertNotCanonical(plan, GitEntry, value);
    }

    // #1441: a linked worktree's `commondir` that is not canonical is refused by the same rule, naming that file.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, "../x/../..")]
    [InlineData(ToolPlanFixture.Load, "../x/../..")]
    [InlineData(ToolPlanFixture.Restore, "./..")]
    [InlineData(ToolPlanFixture.Load, "./..")]
    public void ANonCanonicalCommonDir_IsRefused(string plan, string value)
    {
        (_, string gitDirectory) = PlantLinkedWorktree();
        _ = _fixture.Folder(Path.Combine("main", ".git", "worktrees", "x"));
        string commonFile = Path.Combine(gitDirectory, "commondir");
        File.WriteAllText(commonFile, value + "\n");

        AssertNotCanonical(plan, commonFile, value);
    }

    // The plan is refused naming `file` and the non-canonical `value` it holds, under #1441, before the host packages root is created.
    private void AssertNotCanonical(string plan, string file, string value) =>
        AssertPointerRefused(plan, $"the git pointer {file} names `{value}`, which is not a canonical path");

    // The plan is refused with a message starting `expected`, under #1441, before the host packages root is created.
    private void AssertPointerRefused(string plan, string expected)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan));

        Assert.StartsWith(expected, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("#1441", refusal.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_fixture.HostRoot), "a refused plan created the host packages root");
    }

    // #1441: git trims only a pointer's trailing `\n` and `\r`. A tab before the line end, or any other control character
    // (SOH), is refused; bytes that are not UTF-8 are refused; both in the `.git` pointer and in the worktree's `commondir`,
    // naming the file. The tab row's git directory exists, so only the rule refuses it.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, ".git", "tab", "holds a control character")]
    [InlineData(ToolPlanFixture.Load, ".git", "tab", "holds a control character")]
    [InlineData(ToolPlanFixture.Restore, ".git", "soh", "holds a control character")]
    [InlineData(ToolPlanFixture.Load, ".git", "soh", "holds a control character")]
    [InlineData(ToolPlanFixture.Restore, ".git", "invalid", "is not valid UTF-8: ")]
    [InlineData(ToolPlanFixture.Load, ".git", "invalid", "is not valid UTF-8: ")]
    [InlineData(ToolPlanFixture.Restore, "commondir", "tab", "holds a control character")]
    [InlineData(ToolPlanFixture.Load, "commondir", "tab", "holds a control character")]
    [InlineData(ToolPlanFixture.Restore, "commondir", "invalid", "is not valid UTF-8: ")]
    [InlineData(ToolPlanFixture.Load, "commondir", "invalid", "is not valid UTF-8: ")]
    public void APointerTheGateCannotDecode_IsRefused(string plan, string file, string shape, string expected)
    {
        (_, string gitDirectory) = PlantLinkedWorktree();
        string path = file is "commondir" ? Path.Combine(gitDirectory, "commondir") : GitEntry;
        byte[] bytes = (file, shape) switch
        {
            (".git", "tab") => Encoding.UTF8.GetBytes($"gitdir: {gitDirectory}\t\n"),
            (".git", "soh") => Encoding.UTF8.GetBytes("gitdir: /a\u0001b\n"),
            (".git", _) => [.. Encoding.ASCII.GetBytes("gitdir: /x"), 0xFF, 0x0A],
            (_, "tab") => Encoding.ASCII.GetBytes("../..\t\n"),
            _ => [0xC3, 0x28],
        };
        File.WriteAllBytes(path, bytes);

        AssertPointerRefused(plan, $"the git pointer {path} {expected}");
    }

    // #1441: a trailing space is part of the path git resolves, so `<git directory> ` names a git directory that does not exist
    // although the one without the space does, and gets the missing git directory's refusal.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void APointerWithATrailingSpace_NamesTheSpacedPath(string plan)
    {
        (_, string gitDirectory) = PlantLinkedWorktree();
        File.WriteAllText(GitEntry, $"gitdir: {gitDirectory} \n");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan));

        // The spaced path, then the message's own separator: the refusal names the path with its trailing space.
        Assert.Contains($"{gitDirectory}  ", refusal.Message, StringComparison.Ordinal);
    }

    // The control of the trailing-character rows: a pointer ending in `\r\n`, as git trims it, is accepted and closed.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void APointerEndingInCrLf_IsAccepted(string plan)
    {
        (string common, string gitDirectory) = PlantLinkedWorktree();
        File.WriteAllText(GitEntry, $"gitdir: {gitDirectory}\r\n");

        _ = ToolPlanFixture.PinsOf(_fixture.Plan(plan), GitEntry, common);
    }

    // #1441: the hash the plan pins for the worktree's `.git` is the lowercase-hex SHA-256 of the bytes on disk, and the
    // unchanged pointer passes the comparison after the sandbox.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void APointerFilesPinnedHash_IsTheSha256OfItsBytes(string plan)
    {
        IReadOnlyList<SandboxRootPin> pins = LinkedWorktreePins(plan);

        SandboxRootPin pointer = Assert.Single(pins, pin => pin.File && string.Equals(pin.Path, GitEntry, StringComparison.Ordinal));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(GitEntry))), pointer.ContentSha256);
        SandboxRootPin.RequireUnchanged(pins, SandboxRootPin.AfterExit);
    }
}
