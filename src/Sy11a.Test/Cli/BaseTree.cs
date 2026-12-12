using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.Cli;

// The vacuity base tree (#1120, R-103): a detached git worktree at the base commit, the head's non-production
// paths laid over it, removed again when the value is disposed. Security shape, all fail closed:
// - every git call goes through GitChanges.RunGitAsync, the gate's one git wrapper (GitEnvironment: no hook, no
//   transport, no fsmonitor, no inherited GIT_*, git by its full path from outside the repository); the checkout
//   of `worktree add` converts files, so the repository's filter drivers are neutralized first, as for every
//   gate git that hashes or converts the tree (GitFilterDrivers, #911);
// - the tree lives under the run's own temp root, which must resolve to a place outside the repository, never in
//   the checkout;
// - the base commit is a full hexadecimal object name, never a ref that could read as an option;
// - the overlay copies only regular files, and only along ways the link walk finds clear on both sides: a link in
//   the head checkout or in the base tree refuses the overlay (nothing is read or written through a link);
// - disposal removes the worktree (`git worktree remove --force` of this tree only: never a global
//   `git worktree prune`, which also drops other worktrees' entries) and deletes the directory by descriptor
//   (SafeTreeDelete: the tree is removed entry by entry through the descriptors of the directories that hold
//   them, so a name that is swapped in between the check and the removal is removed as it stands, and a link
//   is never entered), also when the run failed or was cancelled (its own short deadline, not the cancelled
//   token); a cleanup that failed is reported, never swallowed. A run that was killed leaves its tree behind:
//   BaseTreeSweep removes it later.
internal sealed class BaseTree : IAsyncDisposable
{
    private const int Sha1Length = 40;
    private const int Sha256Length = 64;
    private static readonly TimeSpan _cleanupBudget = TimeSpan.FromSeconds(60);

    private readonly string _repositoryRoot;
    private readonly string _workRoot;
    private readonly string _backupRoot;
    private readonly Action<string> _reportCleanupProblem;
    private readonly Dictionary<string, bool> _overlaid = [with(StringComparer.Ordinal)];
    private bool _worktreeAdded;

    private BaseTree(string repositoryRoot, string workRoot, Action<string> reportCleanupProblem)
    {
        _reportCleanupProblem = reportCleanupProblem;
        _repositoryRoot = repositoryRoot;
        _workRoot = workRoot;
        Root = Path.Combine(workRoot, "tree");
        _backupRoot = Path.Combine(workRoot, "base-files");
    }

    // The tree's root: a fully qualified path below the temp root.
    public string Root { get; }

    // The repository-relative paths the overlay has laid over the tree.
    public IReadOnlyCollection<string> OverlaidPaths => _overlaid.Keys;

    // A cleanup that did not complete (null when it did or has not run).
    public string? CleanupProblem { get; private set; }

    public static async Task<BaseTree> CreateAsync(
        string repositoryRoot,
        string tempRoot,
        string baseSha,
        Action<string> reportCleanupProblem,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reportCleanupProblem);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(tempRoot);
        ArgumentNullException.ThrowIfNull(baseSha);

        if (!IsObjectName(baseSha))
        {
            throw new AffectedException($"the base commit {baseSha} is not a full object name");
        }

        if (TempRootRefusal(tempRoot, repositoryRoot) is { } refusal)
        {
            throw new AffectedException(refusal);
        }

        string workRoot = Path.Combine(Path.GetFullPath(tempRoot), "vacuity-" + Guid.NewGuid().ToString("N")[..12]);
        BaseTree tree = new(repositoryRoot, workRoot, reportCleanupProblem);
        try
        {
            _ = Directory.CreateDirectory(workRoot);
            // The git of the filter-driver read is the bounded runner's own (resolved with the
            // ownership check): no git path is resolved here, so no caller can hand in one.
            IReadOnlyList<string> filterSettings = await GitFilterDrivers.NeutralizingArgumentsAsync(repositoryRoot, gitDirectory: null, cancellationToken).ConfigureAwait(false);
            List<string> arguments = [];
            foreach (string setting in filterSettings)
            {
                arguments.Add("-c");
                arguments.Add(setting);
            }

            arguments.AddRange(["worktree", "add", "--detach", tree.Root, baseSha]);
            _ = await GitChanges.RunGitAsync(repositoryRoot, arguments, hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
            tree._worktreeAdded = true;
            return tree;
        }
        catch
        {
            await tree.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Lays the head's version of every path over the tree: a copy of the head working-tree file, or a delete
    // when the head no longer has it. The base version of each path is kept aside first, so a path can be put
    // back (RestoreBase). Returns null on success, or the refusal that stopped it; a refusal leaves the tree
    // partly overlaid and the caller must not use it.
    public string? Overlay(IReadOnlyList<string> headPaths)
    {
        ArgumentNullException.ThrowIfNull(headPaths);

        foreach (string path in headPaths)
        {
            string source = PathHelper.CombineUnderRoot(_repositoryRoot, path);
            string target = PathHelper.CombineUnderRoot(Root, path);
            if (TreeLinkWalk.FirstLink(_repositoryRoot, path) is { } headLink)
            {
                return $"{path}: a link stands on its way in the head checkout ({headLink})";
            }

            if (TreeLinkWalk.FirstLink(Root, path) is { } baseLink)
            {
                return $"{path}: a link stands on its way in the base tree ({baseLink})";
            }

            try
            {
                bool existedAtBase = File.Exists(target);
                if (existedAtBase)
                {
                    BackUp(path, target);
                }

                _overlaid[path] = existedAtBase;
                if (File.Exists(source))
                {
                    _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(source, target, overwrite: true);
                }
                else if (existedAtBase)
                {
                    File.Delete(target);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"{path}: {ex.Message}";
            }
        }

        return null;
    }

    // Puts overlaid paths back to the base version: the kept copy of the file, or no file when the base had none.
    public string? RestoreBase(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        foreach (string path in paths)
        {
            if (!_overlaid.TryGetValue(path, out bool existedAtBase))
            {
                return $"{path}: not an overlaid path";
            }

            string target = PathHelper.CombineUnderRoot(Root, path);

            // PR code has run in the tree since the overlay: the ways are walked again before anything is written.
            if (TreeLinkWalk.FirstLink(Root, path) is { } treeLink)
            {
                return $"{path}: a link stands on its way in the base tree ({treeLink})";
            }

            if (existedAtBase && TreeLinkWalk.FirstLink(_backupRoot, path) is { } backupLink)
            {
                return $"{path}: a link stands on its way in the kept base files ({backupLink})";
            }

            try
            {
                if (existedAtBase)
                {
                    File.Copy(PathHelper.CombineUnderRoot(_backupRoot, path), target, overwrite: true);
                }
                else if (File.Exists(target))
                {
                    File.Delete(target);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"{path}: {ex.Message}";
            }
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        using CancellationTokenSource deadline = new(_cleanupBudget);
        List<string> problems = [];
        if (_worktreeAdded)
        {
            await TryGitAsync(["worktree", "remove", "--force", Root], problems, deadline.Token).ConfigureAwait(false);
        }
        else if (Directory.Exists(Root))
        {
            // A creation that failed half way: git may or may not have registered the tree. Its own entry is
            // removed if it did; a refusal here is no problem (nothing was registered).
            await TryGitAsync(["worktree", "remove", "--force", Root], [], deadline.Token).ConfigureAwait(false);
        }

        try
        {
            if (SafeTreeDelete.IsSupported)
            {
                // The fd-relative delete (the Linux path): the tree is removed by directory
                // descriptors, so a name that is swapped in between the check and the removal is
                // neither entered nor removed, and a link is never followed. Its refusal names the tree's entries
                // in their shown form already; the work root and an exception's message (which
                // names the entry it failed on) are shown the same way here (#1246 m2).
                if (TreeOwnerUid() is { } uid && SafeTreeDelete.Delete(_workRoot, uid) is { } refusal)
                {
                    problems.Add($"could not delete {UntrustedText.Show(_workRoot)}: {refusal}");
                }
            }
            else if (Directory.Exists(_workRoot))
            {
                Directory.Delete(_workRoot, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add($"could not delete {UntrustedText.Show(_workRoot)}: {UntrustedText.Show(ex.Message)}");
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            // The delete's own interop failed (a host whose libc exports none of the entry points
            // it needs): the cleanup is a problem, never a crash of the gate. The failure is named
            // by its type, never by the message of the exception, whose wording is not the check's
            // own.
            problems.Add($"could not delete {UntrustedText.Show(_workRoot)}: the delete failed with {ex.GetType().Name}");
        }

        CleanupProblem = problems.Count is 0 ? null : string.Join("; ", problems);
        if (CleanupProblem is { } problem)
        {
            _reportCleanupProblem(problem);
        }
    }

    private async Task TryGitAsync(string[] arguments, List<string> problems, CancellationToken cancellationToken)
    {
        try
        {
            _ = await GitChanges.RunGitAsync(_repositoryRoot, arguments, hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AffectedException or OperationCanceledException)
        {
            problems.Add($"git {arguments[0]} {arguments[1]}: {ex.Message}");
        }
    }

    // The owner of the tree this run made: the uid every entry of the tree is checked against.
    // It is the effective uid of this run - the account the run runs as, the account the run's
    // own temp root belongs to, which is where the sweep reads its uid from - and never the
    // tree's own owner: an entry another account owns is not ours to remove, and a uid read
    // from the tree itself would compare the tree with itself.
    // Null when the tree is gone or cannot be read: there is then nothing to remove.
    private uint? TreeOwnerUid()
    {
        try
        {
            if (UnixStat.TryLStatOwnerAndMode(_workRoot) is null)
            {
                // The tree is gone (or cannot be read): there is nothing to remove.
                return null;
            }

            return RootUserAdvisory.EffectiveUserId();
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            return null;
        }
    }

    private void BackUp(string path, string target)
    {
        string backup = PathHelper.CombineUnderRoot(_backupRoot, path);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(target, backup, overwrite: true);
    }

    // A full object name: 40 (SHA-1) or 64 (SHA-256) lower-case hexadecimal digits. Nothing that starts with '-'.
    internal static bool IsObjectName(string value) =>
        (value.Length is Sha1Length or Sha256Length) && value.All(static c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    // The temp root must be fully qualified and resolve to a place that is neither the repository nor below it.
    private static string? TempRootRefusal(string tempRoot, string repositoryRoot)
    {
        bool usable = Path.IsPathFullyQualified(tempRoot) && IsOutside(tempRoot, repositoryRoot);
        return usable ? null : $"the temp root {tempRoot} is not a fully qualified path outside the repository {repositoryRoot}; the base tree is never made in the checkout";
    }

    // A path that cannot be resolved counts as inside: the base tree is not made on a guess.
    private static bool IsOutside(string tempRoot, string repositoryRoot)
    {
        string? tempResolved = PathHelper.ResolveFinal(tempRoot);
        string? repositoryResolved = PathHelper.ResolveFinal(repositoryRoot);
        return tempResolved is not null
            && repositoryResolved is not null
            && !PathHelper.PathsEqual(tempResolved, repositoryResolved)
            && !PathHelper.IsUnder(tempResolved, repositoryResolved);
    }
}
