using System.Globalization;
using System.Runtime.Versioning;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Tests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The sweep's failure paths (N13 slice EG): a `git worktree remove` that fails decides by what is left of the tree - an
/// entry git dropped anyway is said nothing about, a tree still on disk is a problem line, a registration whose directory
/// is gone is removed by its own entry - and the guards and the listings that meet a temp root or a temp directory that is
/// gone or cannot be read sweep nothing and report nothing. The failures are made real: a read-only directory (the kernel
/// refuses the unlink), a lock file in a read-only registration entry (git cannot lift the lock).
/// </summary>
public sealed partial class BaseTreeSweepTests
{
    private const UnixFileMode OwnerReadExecute = UnixFileMode.UserRead | UnixFileMode.UserExecute;

    private const UnixFileMode OwnerAll = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private string WorktreesDirectory => Path.Combine(Repository, ".git", "worktrees");

    private static void RequireModesThatBind()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the descriptor-relative delete is Linux behaviour");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process removes a name from a read-only directory");
    }

    // A locked leftover whose registration entry is read-only: `git worktree unlock` cannot remove the lock file, so the
    // forced remove that follows is refused as well. Returns the registration entry.
    private async Task<string> LockBeyondUnlockAsync(string tree)
    {
        _ = await Git.RunAsync(Repository, "worktree", "lock", "--reason", "killed run", tree);
        string entry = Assert.Single(Directory.GetDirectories(WorktreesDirectory));
        File.SetUnixFileMode(entry, OwnerReadExecute);
        return entry;
    }

    // The forced remove fails on a file in a read-only directory of the tree, and git drops the registration entry all the
    // same: the entry is not found, so the sweep says nothing about the remove. The search for the entry passes over a
    // foreign worktree's entry (its gitdir names another tree), an entry with no gitdir and a link standing as an entry,
    // and touches none of them; the work directory's own delete then reports the file it cannot remove.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ARemoveThatFailsAfterGitDroppedTheEntry_ReportsOnlyTheDirectoryRefusalAndLeavesOtherEntriesAsync()
    {
        RequireModesThatBind();
        string baseSha = await InitAsync();
        string stranger = _root.Combine("stranger");
        _ = await Git.RunAsync(Repository, "worktree", "add", "--detach", stranger, baseSha);
        string workRoot = await PlantLeftoverAsync(baseSha, 'a', _oldAge);
        string locked = Path.Combine(workRoot, "tree", "sub");
        _ = Directory.CreateDirectory(locked);
        string kept = Path.Combine(locked, "kept.txt");
        await File.WriteAllTextAsync(kept, "kept", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(locked, OwnerReadExecute);
        Directory.SetLastWriteTimeUtc(workRoot, DateTime.UtcNow - _oldAge);
        string noGitDir = Directory.CreateDirectory(Path.Combine(WorktreesDirectory, "no-gitdir")).FullName;
        string linkTarget = Directory.CreateDirectory(_root.Combine("link-target")).FullName;
        string linkEntry = Path.Combine(WorktreesDirectory, "link-entry");
        _ = Directory.CreateSymbolicLink(linkEntry, linkTarget);
        try
        {
            IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

            string problem = Assert.Single(problems);
            Assert.StartsWith($"could not delete the old vacuity directory {workRoot}: could not remove {kept}: ", problem, StringComparison.Ordinal);
            Assert.True(File.Exists(kept));
            string list = await Git.RunAsync(Repository, "worktree", "list", "--porcelain");
            Assert.Contains("worktree " + stranger, list, StringComparison.Ordinal);
            Assert.DoesNotContain("vacuity-aaaaaaaaaaaa", list, StringComparison.Ordinal);
            Assert.True(Directory.Exists(noGitDir));
            Assert.NotNull(new DirectoryInfo(linkEntry).LinkTarget);
        }
        finally
        {
            File.SetUnixFileMode(locked, OwnerAll);
        }
    }

    // A locked leftover git cannot unlock, whose tree is still on disk: the sweep's own unlock failure is not the problem,
    // the refused remove is, and it names the tree; the registration (found by its gitdir) stays, and so does its lock.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ALockedLeftoverGitCannotUnlock_IsReportedNamingTheTreeAndKeepsItsRegistrationAsync()
    {
        RequireModesThatBind();
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'b', _oldAge);
        string tree = Path.Combine(workRoot, "tree");
        string entry = await LockBeyondUnlockAsync(tree);
        Directory.SetLastWriteTimeUtc(workRoot, DateTime.UtcNow - _oldAge);
        try
        {
            IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

            string problem = Assert.Single(problems);
            Assert.StartsWith($"could not remove the old vacuity tree {tree}: ", problem, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(entry, "locked")));
            Assert.Contains("worktree " + tree, await Git.RunAsync(Repository, "worktree", "list", "--porcelain"), StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(entry, OwnerAll);
        }
    }

    // The refused remove's message is git's, and its stderr is sanitised already (the newline git writes after the lock
    // reason reaches it as \u000A): the problem line shows the whole message the way it shows a path, so that escape's
    // backslash is doubled and no raw newline reaches the line (#1246 m2).
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ARefusedRemove_ShowsGitsMessageNeutralisedAsync()
    {
        RequireModesThatBind();
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, '2', _oldAge);
        string tree = Path.Combine(workRoot, "tree");
        string entry = await LockBeyondUnlockAsync(tree);
        Directory.SetLastWriteTimeUtc(workRoot, DateTime.UtcNow - _oldAge);
        try
        {
            IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

            string problem = Assert.Single(problems);
            Assert.StartsWith($"could not remove the old vacuity tree {tree}: git worktree remove --force {tree} failed (exit 128): ", problem, StringComparison.Ordinal);
            Assert.Contains("lock reason: killed run\\\\u000A", problem, StringComparison.Ordinal);
            Assert.DoesNotContain("\n", problem, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(entry, OwnerAll);
        }
    }

    // The read of the registration entry fails (the repository's .git is swapped for a git file that names a directory
    // that is not there, right after the worktrees were listed): the problem line shows git's message neutralised, so no
    // raw backtick and no raw newline reaches it (#1246 m2). Since git 2.56 the message names the repository's own .git
    // file and never the missing target directory, so the backtick escape of the old wording is no longer exercised here.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ARegistrationEntryThatCannotBeRead_ShowsGitsMessageNeutralisedAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, '3', _oldAge);
        string tree = Path.Combine(workRoot, "tree");

        string problem = Assert.Single(await SweepWithTheGitDirectorySwappedAsync(_root.Combine("gone`dir")));

        Assert.StartsWith(
            $"could not read the registration entry of the old vacuity tree {tree}: git rev-parse --git-common-dir failed (exit 128): fatal: gitfile does not point to a valid repository: {Repository}/.git",
            problem,
            StringComparison.Ordinal);
        Assert.DoesNotContain("`", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", problem, StringComparison.Ordinal);
    }

    // Fails on 52bed11c (#1246): the problem list was unbounded, one line per leftover. Forty registered leftovers each
    // meet a git that cannot read the repository (its .git is swapped for a git file naming a directory that is not
    // there, from the stat seam, right after the worktrees were listed): the sweep returns the first MaxProblems lines
    // and one line that counts the rest.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task FortyLeftoversThatCannotBeRemoved_AreCappedAtTheFirst32AndALineCountingTheRestAsync()
    {
        const int leftovers = 40;

        // BaseTreeSweep.MaxProblems, spelled as its value: the row pins the number, and it compiles on the base too.
        const int shown = 32;
        string baseSha = await InitAsync();
        // From 1: the temp root of 0 would be the run's own (OwnTempName), which is never swept.
        for (int i = 1; i <= leftovers; i++)
        {
            string workRoot = LeftoverWorkRoot(
                Temp,
                i.ToString("x32", CultureInfo.InvariantCulture),
                i.ToString("x12", CultureInfo.InvariantCulture));
            await RegisterLeftoverAsync(baseSha, workRoot, _oldAge);
        }

        IReadOnlyList<string> problems = await SweepWithTheGitDirectorySwappedAsync(_root.Combine("gone"));

        Assert.Equal(shown + 1, problems.Count);
        Assert.All(problems.Take(shown), problem =>
            Assert.StartsWith("could not read the registration entry of the old vacuity tree ", problem, StringComparison.Ordinal));
        Assert.Equal("the sweep of old vacuity trees met 8 more problems, not shown", problems[^1]);
    }

    // The same lock on a tree whose directory is gone: the sweep goes for the registration entry itself, and the entry's
    // delete is refused by the kernel (the entry is read-only), so the refusal names the entry and what in it stays.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ALockedEntryWhoseDirectoryIsGoneAndWhichCannotBeDeleted_IsReportedNamingTheEntryAsync()
    {
        RequireModesThatBind();
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'c', _oldAge);
        string entry = await LockBeyondUnlockAsync(Path.Combine(workRoot, "tree"));
        Directory.Delete(Path.GetDirectoryName(workRoot)!, recursive: true);
        try
        {
            IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

            string problem = Assert.Single(problems);
            string prefix = $"could not delete the registration entry of the old vacuity tree {entry}: could not remove {entry}{Path.DirectorySeparatorChar}";
            Assert.StartsWith(prefix, problem, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(entry, "gitdir")));
            Assert.Equal(2, await WorktreeCountAsync());
        }
        finally
        {
            File.SetUnixFileMode(entry, OwnerAll);
        }
    }

    // The run's own temp root is not a directory (it is gone): the guard refuses the sweep, so even an old leftover stays.
    [Fact]
    public async Task AnOwnTempRootThatIsGone_SweepsNothingAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'd', _oldAge);
        Directory.Delete(OwnTempRoot);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.True(Directory.Exists(Path.Combine(workRoot, "tree")));
        Assert.Equal(2, await WorktreeCountAsync());
    }

    // The temp directory's own facts cannot be read (the stat seam answers nothing for it): the guard refuses the sweep.
    [Fact]
    public async Task ATempDirectoryWhoseFactsCannotBeRead_SweepsNothingAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'e', _oldAge);
        string temp = Path.GetFullPath(Temp);
        BaseTreeSweep.StatRead = (path, follow) => string.Equals(path, temp, StringComparison.Ordinal) ? null : RealStat(path, follow);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.True(Directory.Exists(Path.Combine(workRoot, "tree")));
        Assert.Equal(2, await WorktreeCountAsync());
    }

    // The temp directory vanishes between the guard and its listing (another cleanup wiped it): the listing holds no temp
    // root, nothing throws and nothing is reported; the leftover's registration, whose directory went with it, is cleared.
    [Fact]
    public async Task ATempDirectoryThatVanishesAfterTheGuard_IsListedAsEmptyAsync()
    {
        string baseSha = await InitAsync();
        _ = await PlantLeftoverAsync(baseSha, 'f', _oldAge);
        string temp = Path.GetFullPath(Temp);
        BaseTreeSweep.StatRead = (path, follow) => VanishAfterReading(path, follow, temp);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.False(Directory.Exists(temp));
        Assert.Equal(1, await WorktreeCountAsync());
    }

    // A leftover temp root vanishes between its ownership check and its listing: it holds no work root, nothing throws and
    // nothing is reported; its registration, whose directory went with it, is cleared.
    [Fact]
    public async Task ATempRootThatVanishesAfterItsCheck_IsListedAsEmptyAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, '1', _oldAge);
        string tempRoot = Path.GetFullPath(Path.GetDirectoryName(workRoot)!);
        BaseTreeSweep.StatRead = (path, follow) => VanishAfterReading(path, follow, tempRoot);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.False(Directory.Exists(tempRoot));
        Assert.Equal(1, await WorktreeCountAsync());
    }

    // The stat seam that reads `path` for real and, when it is `vanishing`, removes that directory right after the read:
    // the check sees the directory, the listing that follows does not.
    // The sweep, its stat seam swapping the repository's .git for a git file naming `gone` (a directory that is not
    // there) at the first read of a vacuity directory, right after the worktrees were listed; asserts that the swap ran.
    private async Task<IReadOnlyList<string>> SweepWithTheGitDirectorySwappedAsync(string gone)
    {
        string gitDirectory = Path.Combine(Repository, ".git");
        bool swapped = false;
        BaseTreeSweep.StatRead = (path, follow) =>
        {
            if (!swapped && Path.GetFileName(path).StartsWith("vacuity-", StringComparison.Ordinal))
            {
                swapped = true;
                Directory.Move(gitDirectory, _root.Combine("moved.git"));
                File.WriteAllText(gitDirectory, "gitdir: " + gone + "\n");
            }

            return RealStat(path, follow);
        };

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.True(swapped);
        return problems;
    }

    private static (uint Uid, uint Mode)? VanishAfterReading(string path, bool follow, string vanishing)
    {
        (uint Uid, uint Mode)? facts = RealStat(path, follow);
        if (string.Equals(path, vanishing, StringComparison.Ordinal) && Directory.Exists(vanishing))
        {
            Directory.Delete(vanishing, recursive: true);
        }

        return facts;
    }

    // The sweep's own stat read: the final link followed only when asked.
    private static (uint Uid, uint Mode)? RealStat(string path, bool follow) =>
        follow ? UnixStat.TryStat(path) : UnixStat.TryLStatOwnerAndMode(path);
}
