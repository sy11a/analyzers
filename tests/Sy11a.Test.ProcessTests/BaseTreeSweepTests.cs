using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Tests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The cleanup of the vacuity base tree (#1120, R-103) on a real git repository: the age-based sweep of the trees a killed
/// run left behind (<c>sy11a-test-&lt;guid&gt;/vacuity-&lt;id&gt;/tree</c> and the worktree entry of each), the removal
/// limited to the step's own trees (a foreign worktree is never touched, and no global prune runs), and the cleanup after
/// the time budget ran out or the run was cancelled.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed partial class BaseTreeSweepTests : IDisposable
{
    private const string OwnTempName = "sy11a-test-00000000000000000000000000000000";

    private const UnixFileMode AllAccess = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private static readonly TimeSpan _oldAge = BaseTreeSweep.DefaultAge + TimeSpan.FromHours(1);

    private readonly TempDirectory _root = new();

    private string Repository => _root.Combine("repo");

    private string Temp => _root.Combine("temp");

    private string OwnTempRoot => Path.Combine(Temp, OwnTempName);

    public void Dispose()
    {
        BaseTreeSweep.StatRead = null;
        _root.Dispose();
    }

    private async Task<string> InitAsync()
    {
        await Git.InitAsync(Repository);
        _ = Directory.CreateDirectory(OwnTempRoot);
        string file = Path.Combine(Repository, "src/Lib/A.cs");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "base", TestContext.Current.CancellationToken);
        _ = await Git.RunAsync(Repository, "add", "-A");
        _ = await Git.RunAsync(Repository, "commit", "-q", "-m", "base");
        return await Git.RunAsync(Repository, "rev-parse", "HEAD");
    }

    // The sweep from `ownTempRoot` of the one registered leftover; asserts that its worktree was registered before (two
    // with the main one) and is not after.
    private async Task<IReadOnlyList<string>> SweepTheOneLeftoverAsync(string ownTempRoot)
    {
        int registered = await WorktreeCountAsync();
        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, ownTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Equal(2, registered);
        Assert.Equal(1, await WorktreeCountAsync());
        return problems;
    }

    // The work directory of a leftover below the temp directory `temp`, its run named `runId` (32 hex digits) and its
    // vacuity tree `vacuityId` (12); made, still empty.
    private static string LeftoverWorkRoot(string temp, string runId, string vacuityId)
        => Directory.CreateDirectory(Path.Combine(temp, "sy11a-test-" + runId, "vacuity-" + vacuityId)).FullName;

    // The leftover's worktree registered and checked out in `workRoot`, the directory last written `age` ago.
    private async Task RegisterLeftoverAsync(string baseSha, string workRoot, TimeSpan age)
    {
        _ = await Git.RunAsync(Repository, "worktree", "add", "--detach", Path.Combine(workRoot, "tree"), baseSha);
        Directory.SetLastWriteTimeUtc(workRoot, DateTime.UtcNow - age);
    }

    // A leftover of a killed run: its worktree registered and checked out, its work directory last written `age` ago.
    private async Task<string> PlantLeftoverAsync(string baseSha, char digit, TimeSpan age)
    {
        string workRoot = LeftoverWorkRoot(Temp, new string(digit, 32), new string(digit, 12));
        await RegisterLeftoverAsync(baseSha, workRoot, age);
        return workRoot;
    }

    private async Task<int> WorktreeCountAsync()
    {
        string list = await Git.RunAsync(Repository, "worktree", "list", "--porcelain");
        return list.Split('\n').Count(static line => line.StartsWith("worktree ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnOldLeftover_LosesItsDirectoryAndItsWorktreeEntryAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'a', _oldAge);
        Assert.Equal(2, await WorktreeCountAsync());

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.False(Directory.Exists(workRoot));
        Assert.False(Directory.Exists(Path.GetDirectoryName(workRoot)));
        Assert.Equal(1, await WorktreeCountAsync());
        Assert.False(Directory.Exists(Path.Combine(Repository, ".git", "worktrees")) && Directory.GetDirectories(Path.Combine(Repository, ".git", "worktrees")).Length > 0);
    }

    [Fact]
    public async Task ASevenHourLeftover_IsLeftAlone_BecauseTheSweepAgeIsTheVacuityCapPlusAnHourAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'g', TimeSpan.FromHours(7));

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.True(Directory.Exists(Path.Combine(workRoot, "tree")));
        Assert.Equal(2, await WorktreeCountAsync());
    }

    [Fact]
    public async Task AYoungLeftover_IsLeftAloneAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'b', TimeSpan.FromMinutes(30));

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.True(Directory.Exists(Path.Combine(workRoot, "tree")));
        Assert.Equal(2, await WorktreeCountAsync());
    }

    [Fact]
    public async Task ALeftoverWhoseDirectoryIsGone_LosesOnlyItsWorktreeEntryAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'c', _oldAge);
        Directory.Delete(Path.GetDirectoryName(workRoot)!, recursive: true);
        Assert.Equal(2, await WorktreeCountAsync());

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.Equal(1, await WorktreeCountAsync());
    }

    [Fact]
    public async Task AForeignWorktree_IsLeftAlone_WhateverItsAgeOrStateAsync()
    {
        string baseSha = await InitAsync();
        string stranger = _root.Combine("stranger");
        string lookAlike = Path.Combine(Temp, "keep-me", "vacuity-bbbbbbbbbbbb", "tree");
        string gone = _root.Combine("gone");
        _ = await Git.RunAsync(Repository, "worktree", "add", "--detach", stranger, baseSha);
        _ = await Git.RunAsync(Repository, "worktree", "add", "--detach", lookAlike, baseSha);
        _ = await Git.RunAsync(Repository, "worktree", "add", "--detach", gone, baseSha);
        Directory.Delete(gone, recursive: true);
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(lookAlike)!, DateTime.UtcNow - TimeSpan.FromDays(3));
        _ = await PlantLeftoverAsync(baseSha, 'd', _oldAge);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        // Ours is gone; the stranger, the look-alike and the missing one (which only a global prune would drop) stay.
        string list = await Git.RunAsync(Repository, "worktree", "list", "--porcelain");
        Assert.Empty(problems);
        Assert.Contains("worktree " + stranger, list, StringComparison.Ordinal);
        Assert.Contains("worktree " + lookAlike, list, StringComparison.Ordinal);
        Assert.Contains("worktree " + gone, list, StringComparison.Ordinal);
        Assert.DoesNotContain("vacuity-dddddddddddd", list, StringComparison.Ordinal);
        Assert.True(Directory.Exists(lookAlike));
    }

    // Fails on 52bed11c (#1246): the newline-terminated listing split the path at its newline, so the leftover was not
    // known as registered; its directory went but its registration stayed. The NUL-terminated listing (-z) reads the
    // path whole, and the sweep removes the worktree, its registration with it.
    [Fact]
    public async Task ALeftoverWhosePathHoldsANewline_LosesItsDirectoryAndItsWorktreeEntryAsync()
    {
        string baseSha = await InitAsync();
        string temp = _root.Combine("te\nmp");
        string ownTempRoot = Directory.CreateDirectory(Path.Combine(temp, OwnTempName)).FullName;
        string workRoot = LeftoverWorkRoot(temp, new string('a', 32), new string('a', 12));
        await RegisterLeftoverAsync(baseSha, workRoot, _oldAge);

        Assert.Empty(await SweepTheOneLeftoverAsync(ownTempRoot));
        Assert.False(Directory.Exists(workRoot));
    }

    [Fact]
    public async Task TheRunsOwnTempRoot_IsNotSweptAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = Path.Combine(OwnTempRoot, "vacuity-eeeeeeeeeeee");
        _ = Directory.CreateDirectory(workRoot);
        _ = await Git.RunAsync(Repository, "worktree", "add", "--detach", Path.Combine(workRoot, "tree"), baseSha);
        Directory.SetLastWriteTimeUtc(workRoot, DateTime.UtcNow - TimeSpan.FromDays(3));

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.True(Directory.Exists(Path.Combine(workRoot, "tree")));
        Assert.Equal(2, await WorktreeCountAsync());
    }

    [Fact]
    public async Task DisposingATree_DoesNotPruneAForeignMissingWorktreeAsync()
    {
        string baseSha = await InitAsync();
        string gone = _root.Combine("gone");
        _ = await Git.RunAsync(Repository, "worktree", "add", "--detach", gone, baseSha);
        Directory.Delete(gone, recursive: true);

        BaseTree tree = await BaseTree.CreateAsync(Repository, OwnTempRoot, baseSha, problem => Assert.Fail(problem), TestContext.Current.CancellationToken);
        await tree.DisposeAsync();

        Assert.Null(tree.CleanupProblem);
        Assert.Contains("worktree " + gone, await Git.RunAsync(Repository, "worktree", "list", "--porcelain"), StringComparison.Ordinal);
        Assert.Equal(2, await WorktreeCountAsync());
    }

    [Fact]
    public async Task ATreeWhoseRunWasCancelled_IsRemovedByItsDisposalAsync()
    {
        string baseSha = await InitAsync();
        using CancellationTokenSource run = new();
        BaseTree tree = await BaseTree.CreateAsync(Repository, OwnTempRoot, baseSha, problem => Assert.Fail(problem), run.Token);
        Assert.Equal(2, await WorktreeCountAsync());

        await run.CancelAsync();
        await tree.DisposeAsync();

        Assert.Null(tree.CleanupProblem);
        Assert.False(Directory.Exists(tree.Root));
        Assert.Empty(Directory.GetFileSystemEntries(OwnTempRoot));
        Assert.Equal(1, await WorktreeCountAsync());
    }

    [Fact]
    public async Task AStepWhoseBudgetRanOut_ReportsTimeGuardLeavesNothingBehindAndSweepsOldTreesAsync()
    {
        string baseSha = await InitAsync();
        string leftover = await PlantLeftoverAsync(baseSha, 'f', _oldAge);
        VacuityInputs vacuity = VacuityFor(baseSha, TimeSpan.Zero);

        List<ToolProblem> problems = [];
        List<VacuityVerdict> verdicts = await VacuityStep.JudgeAsync([Row()], [], RunInputs(), vacuity, problems, TestContext.Current.CancellationToken);

        VacuityVerdict verdict = Assert.Single(verdicts);
        Assert.Equal(VacuityUnrunKind.TimeGuard, verdict.UnrunKind);
        Assert.Empty(problems);
        Assert.False(Directory.Exists(leftover));
        Assert.Empty(Directory.GetFileSystemEntries(OwnTempRoot));
        Assert.Equal(1, await WorktreeCountAsync());
    }

    [Fact]
    public async Task AStepWhoseRunWasCancelled_ThrowsAndLeavesNothingBehindAsync()
    {
        string baseSha = await InitAsync();
        VacuityInputs vacuity = VacuityFor(baseSha, TimeSpan.FromMinutes(5));
        using CancellationTokenSource run = new();
        await run.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await VacuityStep.JudgeAsync([Row()], [], RunInputs(), vacuity, [], run.Token));

        Assert.Empty(Directory.GetFileSystemEntries(OwnTempRoot));
        Assert.Equal(1, await WorktreeCountAsync());
    }

    // A link planted where a candidate is expected is not followed: its target and everything in it survive.
    [Fact]
    public async Task ALinkPlantedAsATempRoot_IsNotFollowedAsync()
    {
        _ = await InitAsync();
        string outside = _root.Combine("outside");
        string victim = Path.Combine(outside, "vacuity-aaaaaaaaaaaa");
        _ = Directory.CreateDirectory(victim);
        await File.WriteAllTextAsync(Path.Combine(victim, "precious.txt"), "keep", TestContext.Current.CancellationToken);
        Directory.SetLastWriteTimeUtc(victim, DateTime.UtcNow - TimeSpan.FromDays(3));
        string link = Path.Combine(Temp, "sy11a-test-" + new string('a', 32));
        _ = Directory.CreateSymbolicLink(link, outside);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(victim, "precious.txt"), TestContext.Current.CancellationToken));
        Assert.NotNull(new DirectoryInfo(link).LinkTarget);
    }

    [Fact]
    public async Task ALinkPlantedAsAWorkRoot_IsNotFollowedAsync()
    {
        _ = await InitAsync();
        string outside = _root.Combine("outside");
        _ = Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "precious.txt"), "keep", TestContext.Current.CancellationToken);
        string tempRoot = Path.Combine(Temp, "sy11a-test-" + new string('b', 32));
        _ = Directory.CreateDirectory(tempRoot);
        _ = Directory.CreateSymbolicLink(Path.Combine(tempRoot, "vacuity-bbbbbbbbbbbb"), outside);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(outside, "precious.txt"), TestContext.Current.CancellationToken));
    }

    // A link inside a swept work directory is unlinked, never entered.
    [Fact]
    public async Task ALinkInsideAnOldWorkRoot_IsRemovedButItsTargetSurvivesAsync()
    {
        string baseSha = await InitAsync();
        string outside = _root.Combine("outside");
        _ = Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "precious.txt"), "keep", TestContext.Current.CancellationToken);
        string workRoot = await PlantLeftoverAsync(baseSha, 'c', _oldAge);
        string backups = Path.Combine(workRoot, "base-files");
        _ = Directory.CreateDirectory(backups);
        _ = Directory.CreateSymbolicLink(Path.Combine(backups, "link"), outside);
        Directory.SetLastWriteTimeUtc(workRoot, DateTime.UtcNow - _oldAge);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.False(Directory.Exists(workRoot));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(outside, "precious.txt"), TestContext.Current.CancellationToken));
    }

    // A directory of another owner is skipped; the read of the owner is the sweep's seam.
    [Fact]
    public async Task ADirectoryOwnedByAnotherUser_IsSkippedAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'd', _oldAge);
        string foreignRoot = Path.GetDirectoryName(workRoot)!;
        try
        {
            BaseTreeSweep.StatRead = (path, follow) =>
            {
                (uint Uid, uint Mode)? real = follow ? UnixStat.TryStat(path) : UnixStat.TryLStatOwnerAndMode(path);
                return real is { } facts && string.Equals(path, foreignRoot, StringComparison.Ordinal) ? (facts.Uid + 1, facts.Mode) : real;
            };

            IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

            Assert.Empty(problems);
            Assert.True(Directory.Exists(Path.Combine(workRoot, "tree")));
            Assert.Equal(2, await WorktreeCountAsync());
        }
        finally
        {
            BaseTreeSweep.StatRead = null;
        }
    }

    // The temp directory that others can write to without the sticky bit: nothing is swept. With the sticky bit it is.
    [Fact]
    public async Task AWorldWritableTempDirectoryWithoutTheStickyBit_SweepsNothingAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'e', _oldAge);
        File.SetUnixFileMode(Temp, AllAccess);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.True(Directory.Exists(Path.Combine(workRoot, "tree")));
        Assert.Equal(2, await WorktreeCountAsync());
    }

    [Fact]
    public async Task AWorldWritableTempDirectoryWithTheStickyBit_IsSweptAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'e', _oldAge);
        File.SetUnixFileMode(Temp, AllAccess | UnixFileMode.StickyBit);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.False(Directory.Exists(workRoot));
        Assert.Equal(1, await WorktreeCountAsync());
    }

    // The other-writable check is the work directory's own, not only the temp directory's: a work directory that others can
    // write to without the sticky bit is not trusted as the run's own and is skipped whole (its tree and its entry stay).
    [Fact]
    public async Task AWorldWritableWorkDirectoryWithoutTheStickyBit_IsSkippedAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'f', _oldAge);
        File.SetUnixFileMode(workRoot, AllAccess);
        Directory.SetLastWriteTimeUtc(workRoot, DateTime.UtcNow - _oldAge);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.True(Directory.Exists(Path.Combine(workRoot, "tree")));
        Assert.Equal(2, await WorktreeCountAsync());
    }

    // A tree another sweep (or the run's own cleanup) already removed is success: no problem line, the entry is cleared.
    [Fact]
    public async Task ATreeThatIsAlreadyRemoved_GivesNoProblemLineAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'a', _oldAge);
        Directory.Delete(Path.Combine(workRoot, "tree"), recursive: true);
        Directory.SetLastWriteTimeUtc(workRoot, DateTime.UtcNow - _oldAge);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.False(Directory.Exists(workRoot));
        Assert.Equal(1, await WorktreeCountAsync());
    }

    // A second sweep over the tree the first already removed finds nothing and reports nothing.
    [Fact]
    public async Task ASecondSweep_AfterTheFirstClearedTheLeftover_GivesNoProblemLineAsync()
    {
        string baseSha = await InitAsync();
        _ = await PlantLeftoverAsync(baseSha, 'b', _oldAge);

        IReadOnlyList<string> first = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);
        IReadOnlyList<string> second = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(first);
        Assert.Empty(second);
        Assert.Equal(1, await WorktreeCountAsync());
    }

    // A worktree the killed run left LOCKED (a real lock file in its registration entry): git refuses a plain forced
    // remove of a locked tree, so the sweep unlocks first and the tree, its directory and its registration all go.
    [Fact]
    public async Task ALockedLeftoverWorktree_IsUnlockedAndClearedAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'c', _oldAge);
        string tree = Path.Combine(workRoot, "tree");
        _ = await Git.RunAsync(Repository, "worktree", "lock", "--reason", "killed run", tree);
        Assert.Contains("locked", await Git.RunAsync(Repository, "worktree", "list", "--porcelain"), StringComparison.Ordinal);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.False(Directory.Exists(workRoot));
        Assert.Equal(1, await WorktreeCountAsync());
    }

    // The locked entry whose directory is already gone is cleared too, on the sweep's second loop: only the shape-checked
    // registration entry is left to remove.
    [Fact]
    public async Task ALockedWorktreeWhoseDirectoryIsGone_LosesItsRegistrationAsync()
    {
        string baseSha = await InitAsync();
        string workRoot = await PlantLeftoverAsync(baseSha, 'd', _oldAge);
        string tree = Path.Combine(workRoot, "tree");
        _ = await Git.RunAsync(Repository, "worktree", "lock", "--reason", "killed run", tree);
        Directory.Delete(workRoot, recursive: true);

        IReadOnlyList<string> problems = await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, DateTime.UtcNow, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.Equal(1, await WorktreeCountAsync());
    }

    private VacuityInputs VacuityFor(string baseSha, TimeSpan budget) =>
        new(Repository, "dotnet", OwnTempRoot, new ChangeSet("origin/master", baseSha, []), new ProjectGraph(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)), budget);

    private static VacuityRow Row()
    {
        TestMethodDeclaration declaration = new("C.M", 1, 1, Skipped: false, "hash", PinsReason: null, IsTheory: false, InlineDataCount: 0, OnlyInlineData: false);
        return new VacuityRow("C.M", "tests/T/T.cs", "tests/T", declaration, Base: null);
    }

    private static AffectedRunInputs RunInputs() => NoChangeInputs.RunInputs();
}
