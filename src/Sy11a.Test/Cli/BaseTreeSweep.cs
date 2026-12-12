using System.Globalization;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;

namespace Sy11a.Test.Cli;

// The age-based sweep of vacuity leftovers (#1120, R-103). A run that was killed (SIGKILL, the out-of-memory
// reaper, a power loss) never disposes its BaseTree: `<temp>/sy11a-test-<guid>/vacuity-<id>/tree` stays on disk
// together with the repository's `.git/worktrees/treeN` entry. The sweep runs before the next base tree is made
// and removes, per leftover tree, with `git worktree remove --force <tree>` (never a global `git worktree prune`,
// which would also drop the entries of worktrees that are not ours), then deletes the work directory.
// What is ours: exactly a path of the shape `<temp>/sy11a-test-<32 hex>/vacuity-<12 hex>/tree` below the run's
// own temp directory. A worktree anywhere else, or of another shape, is left alone; so is a work directory
// younger than the age limit (another run may be using it) and the run's own temp root.
// The temp directory is often the shared, sticky /tmp, so the sweep fails closed (a review finding on the
// first version, which recursed into any old directory of that name):
// - it sweeps nothing when the parent directory is group- or world-writable without the sticky bit, or when
//   the stat read is not available on the host;
// - a candidate (the temp root and its work directory) is swept only when an lstat names a real directory,
//   not a link, owned by the current user (the owner of the run's own temp root, which this run made), and
//   not one another user can write in (not writable by the group or the others, or writable with the sticky
//   bit); anything else is skipped silently;
// - a name that is gone is a success: the leftover is gone all the same, and the sweep says nothing about
//   it (another run may have cleaned it up in between);
// - a locked worktree is unlocked before it is removed (the lock is a refusal waiting to happen), and a
//   tree whose directory is gone loses its registration entry - the `.git/worktrees/<name>` of that tree
//   alone, named by the entry's own `gitdir` file - so the next sweep does not come back to it;
// - the deletion follows no link: the registered tree goes through `git worktree remove --force`, the rest is
//   removed by directory descriptor (SafeTreeDelete): every entry is read in the directory that holds it
//   (fstatat with AT_SYMLINK_NOFOLLOW) and checked as owned by the current user, a link is unlinked and never
//   entered, an entry swapped in between that read and the open is neither entered nor removed (the refusal
//   names it), and the directories are removed with a plain rmdir. A host that cannot take the fd-relative
//   delete keeps the managed walk, where every entry is lstat-checked right before it is removed;
// - every name, path and exception message a problem line carries is shown neutralised (UntrustedText.Show):
//   the paths are the tree's own, and git's failure message names the tree;
// - the list of problems is capped (MaxProblems): a temp directory that holds many leftovers the sweep cannot
//   remove names the first of them and the count of the rest, never an unbounded list (#1246).
internal static class BaseTreeSweep
{
    // The age a leftover must have to be swept: the cap of the vacuity budget (CliRoot's own cap)
    // plus an hour of margin. A vacuity run may last as long as the cap, and a work root's mtime
    // does not change while the run holds it - so a shorter age would let the next run's sweep
    // remove the tree of a run that is still going.
    internal static readonly TimeSpan DefaultAge = TimeSpan.FromMinutes(CliRoot.MaxVacuityTimeoutMinutes) + TimeSpan.FromHours(1);

    private static readonly TimeSpan _deadline = TimeSpan.FromSeconds(60);

    private const string TempRootPrefix = "sy11a-test-";
    private const string WorkRootPrefix = "vacuity-";
    private const int TempRootDigits = 32;
    private const int WorkRootDigits = 12;

    // `sy11a-test-` and 32 lower-case hexadecimal digits: the shape CommonSteps.CreateTempRoot makes.
    private static bool IsTempRootName(string name) => HasShape(name, TempRootPrefix, TempRootDigits);

    // `vacuity-` and 12 lower-case hexadecimal digits: the shape BaseTree.CreateAsync makes.
    private static bool IsWorkRootName(string name) => HasShape(name, WorkRootPrefix, WorkRootDigits);

    private static bool HasShape(string name, string prefix, int digits)
    {
        return name.StartsWith(prefix, StringComparison.Ordinal)
            && name.Length == prefix.Length + digits
            && name.Skip(prefix.Length).All(static c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
    }

    // The stat read of the sweep: (owner uid, mode) of a path, following a final link only when asked.
    // A test replaces it to play another owner; null means the read failed.
    internal static Func<string, bool, (uint Uid, uint Mode)?>? StatRead { get; set; }

    // The most problem lines one sweep returns; the lines past it are counted in one closing line.
    internal const int MaxProblems = 32;

    private const uint StickyBit = 0x200;
    private const uint GroupOrOtherWrite = 0x12;

    // Returns the problems the sweep met (empty when it worked), at most MaxProblems of them and a line that
    // counts the rest; it never throws for a leftover it cannot remove.
    public static async Task<IReadOnlyList<string>> RunAsync(
        string repositoryRoot,
        string ownTempRoot,
        TimeSpan olderThan,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        List<string> problems = await CollectAsync(repositoryRoot, ownTempRoot, olderThan, utcNow, cancellationToken).ConfigureAwait(false);
        if (problems.Count <= MaxProblems)
        {
            return problems;
        }

        int rest = problems.Count - MaxProblems;
        problems.RemoveRange(MaxProblems, rest);
        problems.Add(string.Create(CultureInfo.InvariantCulture, $"the sweep of old vacuity trees met {rest} more problems, not shown"));
        return problems;
    }

    // The sweep and every problem it met, uncapped.
    private static async Task<List<string>> CollectAsync(
        string repositoryRoot,
        string ownTempRoot,
        TimeSpan olderThan,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(ownTempRoot);

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_deadline);
        List<string> problems = [];
        try
        {
            string own = Path.GetFullPath(ownTempRoot);
            string? parent = Path.GetDirectoryName(own);
            if (parent is null || !Directory.Exists(parent))
            {
                return problems;
            }

            // The guard's answer: the run's own temp root's facts when the sweep may go on, the
            // refusal's text when it may not. The facts travel with the answer, so the run's own temp
            // root is read once and the sweep never asks a nullable for a value it does not have.
            (string? refusal, (uint Uid, uint Mode)? facts) = SweepRefusal(own, parent);
            if (refusal is not null)
            {
                return problems;
            }

            if (facts is not { } ownFacts)
            {
                return problems;
            }

            await SweepAsync(repositoryRoot, parent, own, ownFacts, olderThan, utcNow, problems, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AffectedException or IOException or UnauthorizedAccessException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            problems.Add("the sweep of old vacuity trees stopped: " + UntrustedText.Show(ex.Message));
        }

        return problems;
    }

    // The sweep proper: it runs after RunAsync's fail-closed guards, over the old work roots and over the
    // registered worktrees whose directory is gone.
    private static async Task SweepAsync(
        string repositoryRoot,
        string parent,
        string own,
        (uint Uid, uint Mode) ownFacts,
        TimeSpan olderThan,
        DateTime utcNow,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        uint uid = ownFacts.Uid;
        Dictionary<string, bool> registered = await RegisteredTreesAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        foreach (string workRoot in OldWorkRoots(parent, own, uid, olderThan, utcNow))
        {
            string tree = Path.Combine(workRoot, "tree");
            if (registered.Remove(tree, out bool locked))
            {
                await RemoveTreeAsync(repositoryRoot, tree, locked, uid, problems, cancellationToken).ConfigureAwait(false);
            }

            DeleteEntry(workRoot, uid, problems, "the old vacuity directory");
            DeleteIfEmpty(Path.GetDirectoryName(workRoot)!);
        }

        // Entries whose directory is gone (a wiped tmpfs): ours by shape, stale because a live run's directory exists.
        foreach (string tree in registered.Keys.Where(path => IsOurTreePath(path, parent, own) && !Directory.Exists(path)).Order(StringComparer.Ordinal))
        {
            await RemoveTreeAsync(repositoryRoot, tree, registered[tree], uid, problems, cancellationToken).ConfigureAwait(false);
        }
    }

    private static (uint Uid, uint Mode)? Stat(string path, bool follow)
    {
        try
        {
            if (StatRead is { } read)
            {
                return read(path, follow);
            }

            if (UnixStat.HostLimitation("the vacuity sweep") is not null)
            {
                return null;
            }

            return follow ? UnixStat.TryStat(path) : UnixStat.TryLStatOwnerAndMode(path);
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            return null;
        }
    }

    // Why nothing is swept, or the run's own temp root's facts when the sweep may go on: the run's
    // own temp root is a real directory this user made, and its parent is a directory that others
    // cannot rename entries in (not writable by group or others, or writable with the sticky bit).
    // The two arms are exclusive, and the facts travel with the answer, so the sweep reads the run's
    // own temp root once and never asks a nullable for a value it does not have.
    private static (string? Refusal, (uint Uid, uint Mode)? Facts) SweepRefusal(string own, string parent)
    {
        (uint Uid, uint Mode)? ownFacts = Stat(own, follow: false);
        if (ownFacts is not { } mine || !UnixStat.IsDirectory(mine.Mode))
        {
            return ("the run's temp root is not a real directory", null);
        }

        (uint Uid, uint Mode)? parentFacts = Stat(parent, follow: true);
        if (parentFacts is not { } up || !UnixStat.IsDirectory(up.Mode))
        {
            return ("the temp directory cannot be read", null);
        }

        return IsNotOpenToOthers(up.Mode)
            ? (null, mine)
            : ("the temp directory is writable by others without the sticky bit", null);
    }

    // Whether the mode keeps the others out of the directory: not writable by the group or by the
    // others, or writable with the sticky bit (the shared /tmp, where each user owns what they made).
    private static bool IsNotOpenToOthers(uint mode) =>
        (mode & GroupOrOtherWrite) is 0 || (mode & StickyBit) is not 0;

    // A real directory (not a link) owned by the current user, and not one another user can write in:
    // a directory the group or the others may write in (without the sticky bit) is left alone, whatever
    // its age - what is written in it is not ours to remove.
    private static bool IsOwnedDirectory(string path, uint uid)
    {
        return Stat(path, follow: false) is { } facts
            && facts.Uid == uid
            && UnixStat.IsDirectory(facts.Mode)
            && IsNotOpenToOthers(facts.Mode);
    }

    // The vacuity work directories below the other temp roots that are older than the limit.
    private static IEnumerable<string> OldWorkRoots(string parent, string own, uint uid, TimeSpan olderThan, DateTime utcNow)
    {
        foreach (string tempRoot in TempRoots(parent))
        {
            if (!IsTempRootName(Path.GetFileName(tempRoot)) || string.Equals(Path.GetFullPath(tempRoot), own, StringComparison.Ordinal) || !IsOwnedDirectory(tempRoot, uid))
            {
                continue;
            }

            foreach (string workRoot in WorkRoots(tempRoot))
            {
                if (IsWorkRootName(Path.GetFileName(workRoot)) && IsOwnedDirectory(workRoot, uid) && utcNow - Directory.GetLastWriteTimeUtc(workRoot) >= olderThan)
                {
                    yield return Path.GetFullPath(workRoot);
                }
            }
        }
    }

    // The temp roots below the temp directory: a temp directory that is gone holds no temp root, and
    // the other temp roots are swept all the same.
    private static List<string> TempRoots(string parent)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(parent)];
        }
        catch (IOException)
        {
            // The temp directory is gone: there is nothing in it to sweep.
            return [];
        }
    }

    // The work roots of one temp root: a temp root that is gone holds no work root, and the other
    // temp roots are swept all the same.
    private static List<string> WorkRoots(string tempRoot)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(tempRoot)];
        }
        catch (IOException)
        {
            // The temp root is gone: there is nothing in it to sweep.
            return [];
        }
    }

    private static bool IsOurTreePath(string path, string parent, string own)
    {
        string? workRoot = Path.GetDirectoryName(path);
        string? tempRoot = workRoot is null ? null : Path.GetDirectoryName(workRoot);
        return string.Equals(Path.GetFileName(path), "tree", StringComparison.Ordinal)
            && workRoot is not null
            && tempRoot is not null
            && IsWorkRootName(Path.GetFileName(workRoot))
            && IsTempRootName(Path.GetFileName(tempRoot))
            && string.Equals(Path.GetDirectoryName(tempRoot), parent, StringComparison.Ordinal)
            && !string.Equals(tempRoot, own, StringComparison.Ordinal);
    }

    // The registered worktrees and their locks: the porcelain listing names every worktree by its
    // path and marks a locked one with a "locked" attribute of its own. The lock is read here, from the
    // listing's own shape, and never from the wording of a git message (which differs across git
    // versions and locales). The listing is NUL-terminated (`-z`): every attribute ends with a NUL and
    // an empty one ends a worktree's record, so a path that holds a newline (or a lock reason that
    // spells a `worktree ` line) is read as the one attribute it is (#1246).
    private static async Task<Dictionary<string, bool>> RegisteredTreesAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        string list = await GitChanges.RunGitAsync(repositoryRoot, ["worktree", "list", "--porcelain", "-z"], hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
        Dictionary<string, bool> trees = [with(StringComparer.Ordinal)];
        string? current = null;
        foreach (string attribute in list.Split('\0'))
        {
            const string Prefix = "worktree ";
            if (attribute.Length is 0)
            {
                // The end of one worktree's record.
                current = null;
                continue;
            }

            if (attribute.StartsWith(Prefix, StringComparison.Ordinal))
            {
                current = attribute[Prefix.Length..];
                trees[current] = false;
                continue;
            }

            if (current is not null && (attribute is "locked" || attribute.StartsWith("locked ", StringComparison.Ordinal)))
            {
                trees[current] = true;
            }
        }

        return trees;
    }

    // The removal of one registered tree: a locked worktree is unlocked first (the lock is a refusal
    // waiting to happen - `git worktree remove` refuses a locked tree), and a tree that is gone - its
    // directory or its registration - is a success the sweep says nothing about.
    private static async Task RemoveTreeAsync(
        string repositoryRoot,
        string tree,
        bool locked,
        uint uid,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        if (locked)
        {
            await UnlockAsync(repositoryRoot, tree, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            _ = await GitChanges.RunGitAsync(repositoryRoot, ["worktree", "remove", "--force", tree], hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
            return;
        }
        catch (AffectedException ex)
        {
            // The removal did not work: what is left of the tree decides whether that is a problem
            // or the tree's own absence.
            string? entry = await RegistrationEntryAsync(repositoryRoot, tree, problems, cancellationToken).ConfigureAwait(false);
            if (entry is null)
            {
                // The tree is not registered any more: there is nothing of it left in the repository,
                // and the sweep says nothing about it (another sweep may have removed it in between).
                return;
            }

            if (Directory.Exists(tree))
            {
                problems.Add($"could not remove the old vacuity tree {UntrustedText.Show(tree)}: {UntrustedText.Show(ex.Message)}");
                return;
            }

            // The tree's directory is gone: there was nothing to remove, and the registration entry
            // would keep the next sweep coming back to it. The entry of this tree alone is removed.
            DeleteEntry(entry, uid, problems, "the registration entry of the old vacuity tree");
        }
    }

    // The unlocking of one locked worktree: the lock is ours (the tree is ours by shape), and a lock
    // that is gone already is not a problem - the removal that follows is the one that decides.
    private static async Task UnlockAsync(string repositoryRoot, string tree, CancellationToken cancellationToken)
    {
        try
        {
            _ = await GitChanges.RunGitAsync(repositoryRoot, ["worktree", "unlock", tree], hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException)
        {
            // The lock could not be lifted: the removal that follows reports what it meets.
        }
    }

    // The registration entry of one tree: the directory under the repository's common git directory's
    // `worktrees` whose `gitdir` file names this tree's own `.git` file. Null when the tree is not
    // registered. Only an entry of that shape - a real directory of a plain name, and a `gitdir` that
    // names exactly this tree - is this tree's: another worktree's entry is never touched.
    private static async Task<string?> RegistrationEntryAsync(
        string repositoryRoot,
        string tree,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        string? commonDirectory;
        try
        {
            commonDirectory = await CommonGitDirectoryAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            problems.Add($"could not read the registration entry of the old vacuity tree {UntrustedText.Show(tree)}: {UntrustedText.Show(ex.Message)}");
            return null;
        }

        if (commonDirectory is null)
        {
            return null;
        }

        string expected = Path.Combine(Path.GetFullPath(tree), ".git");
        foreach (string entry in RegistrationEntries(Path.Combine(commonDirectory, "worktrees")))
        {
            if (IsRegistrationOf(entry, expected))
            {
                return entry;
            }
        }

        return null;
    }

    // The repository's common git directory: the directory that holds the `worktrees` entries of the
    // linked worktrees (the main worktree's own git directory, for a repository that is not a linked
    // worktree itself). Null when git does not name one.
    private static async Task<string?> CommonGitDirectoryAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        string output = await GitChanges.RunGitAsync(repositoryRoot, ["rev-parse", "--git-common-dir"], hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
        string path = output.Trim();
        if (path.Length is 0)
        {
            return null;
        }

        return Path.GetFullPath(Path.IsPathFullyQualified(path) ? path : Path.Combine(repositoryRoot, path));
    }

    // The registration entries under the repository's `worktrees` directory: the directories there are
    // the admin entries of the worktrees. A directory that is gone holds no entry at all.
    private static List<string> RegistrationEntries(string worktreesDirectory)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(worktreesDirectory)];
        }
        catch (IOException)
        {
            // There is no `worktrees` directory: no worktree is registered, and there is nothing to
            // remove.
            return [];
        }
    }

    // Whether the registration entry is this tree's: the entry is a real directory (not a link) of a
    // plain name, and its `gitdir` file names this tree's own `.git` file. An entry that cannot be
    // read is not known to be this tree's, and it stays where it is.
    private static bool IsRegistrationOf(string entry, string expected)
    {
        string name = Path.GetFileName(entry);
        if (name.Length is 0 || name is "." or ".." || name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        if (Stat(entry, follow: false) is not { } facts || !UnixStat.IsDirectory(facts.Mode))
        {
            return false;
        }

        try
        {
            string content = File.ReadAllText(Path.Combine(entry, "gitdir")).Trim();
            return string.Equals(Path.GetFullPath(content), expected, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The entry cannot be read: it is not known to be this tree's, and it stays where it is.
            return false;
        }
    }

    // Deletes a directory the step made, following no link: on a host that can take it the tree is removed
    // by directory descriptor (SafeTreeDelete), so a name that is swapped in between the check and the removal
    // is neither entered nor removed, and the refusal names it; a host that cannot take it keeps the managed walk,
    // where every entry is lstat-checked right before it is removed. In both: a link, a file or any other
    // non-directory found at a name is unlinked and never entered, and a directory that is not owned by the
    // current user is left (and so is its parent, which stays non-empty). A name that is gone is a success: the
    // leftover is gone all the same, and the sweep says nothing about it.
    private static void DeleteEntry(string path, uint uid, List<string> problems, string subject)
    {
        try
        {
            if (SafeTreeDelete.IsSupported)
            {
                // The fd-relative delete (the Linux path): the tree is removed by directory descriptors, so a
                // name that is swapped in between the check and the removal is neither entered nor removed, and a
                // link is never followed. Its refusal names the entries in their shown form already; the path and an
                // exception's message (which names the entry it failed on) are shown the same way (#1246 m2).
                if (SafeTreeDelete.Delete(path, uid) is { } refusal)
                {
                    problems.Add($"could not delete {subject} {UntrustedText.Show(path)}: {refusal}");
                }

                return;
            }

            DeleteWalk(path, uid);
        }
        catch (FileNotFoundException)
        {
            // The entry is gone: the delete did what it was asked to do.
        }
        catch (DirectoryNotFoundException)
        {
            // The entry is gone: the delete did what it was asked to do.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add($"could not delete {subject} {UntrustedText.Show(path)}: {UntrustedText.Show(ex.Message)}");
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            // The delete's own interop failed (a host whose libc exports none of the entry points
            // it needs): the sweep reports it, it never crashes the gate. The failure is named by
            // its type, never by the message of the exception, whose wording is not the check's own.
            problems.Add($"could not delete {subject} {UntrustedText.Show(path)}: the delete failed with {ex.GetType().Name}");
        }
    }

    // The managed walk, kept for the host that cannot take the fd-relative delete: every entry is
    // lstat-checked right before it is removed, a link is unlinked and never entered, and a directory
    // that is not owned by the current user is left (and so is its parent, which stays non-empty).
    private static void DeleteWalk(string path, uint uid)
    {
        if (Stat(path, follow: false) is not { } facts || facts.Uid != uid)
        {
            return;
        }

        if (!UnixStat.IsDirectory(facts.Mode))
        {
            File.Delete(path);
            return;
        }

        foreach (string child in Directory.EnumerateFileSystemEntries(path))
        {
            DeleteWalk(child, uid);
        }

        Directory.Delete(path, recursive: false);
    }

    // The old temp root goes away with its last work directory; one that still holds anything stays.
    private static void DeleteIfEmpty(string tempRoot)
    {
        try
        {
            if (Directory.Exists(tempRoot) && !Directory.EnumerateFileSystemEntries(tempRoot).Any())
            {
                Directory.Delete(tempRoot);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another run may have put something there in between: the directory stays.
        }
    }
}
