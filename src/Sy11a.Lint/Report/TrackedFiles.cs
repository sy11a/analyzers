using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Lint.Report;

internal sealed class TrackedFiles
{
    private static readonly TimeSpan _gitTimeout = TimeSpan.FromMinutes(1);

    // The tracked and ignored listings match a path the way the
    // repository itself does (PathHelper.PathCaseComparerFor — git's
    // own core.ignorecase, read once per repository root): the sets of
    // one TrackedFiles instance are built under the rule of the root
    // they were listed from, and the sets carry the rule. The rule of a
    // root no git answered is Ordinal, the answer that never folds two
    // distinct paths.

    private static readonly IReadOnlyList<string> _lsFilesArgs = ["ls-files", "--recurse-submodules", "-z"];

    // The ignored listing cannot take --recurse-submodules: git rejects the combination
    // with --others ("ls-files --recurse-submodules unsupported mode"), so ignored files
    // inside submodules are not collected and files there fail closed (they count).
    // --directory collapses ignored directories (bin/, obj/, node_modules/, ...) into
    // single `dir/` entries instead of listing every file inside them; IsIgnored
    // matches those entries against the ancestors of a path.
    private static readonly IReadOnlyList<string> _lsFilesIgnoredArgs =
        ["ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "-z"];

    private readonly string _repositoryRoot;
    private readonly HashSet<string> _tracked;
    private readonly HashSet<string> _ignored;

    private TrackedFiles(string repositoryRoot, HashSet<string> tracked, HashSet<string> ignored, bool gitAvailable, ToolProblem? gitProblem)
    {
        _repositoryRoot = repositoryRoot;
        _tracked = tracked;
        _ignored = ignored;
        GitAvailable = gitAvailable;
        GitProblem = gitProblem;
    }

    public bool GitAvailable { get; }

    public ToolProblem? GitProblem { get; }

    // No repository root was given, so no rule was read: the Ordinal
    // rule, the one that never folds two distinct paths.
    public static TrackedFiles Unavailable { get; } =
        new(string.Empty, [with(StringComparer.Ordinal)], [with(StringComparer.Ordinal)], gitAvailable: false, gitProblem: null);

    public static async Task<TrackedFiles> LoadAsync(string repositoryRoot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        StringComparer pathComparer = PathHelper.PathCaseComparerFor(repositoryRoot);
        string rootGitEntry = Path.Combine(repositoryRoot, ".git");
        if (!Directory.Exists(rootGitEntry) && !File.Exists(rootGitEntry))
        {
            DirectoryInfo? ancestor = Directory.GetParent(repositoryRoot);
            while (ancestor is not null)
            {
                string parentGitEntry = Path.Combine(ancestor.FullName, ".git");
                if (Directory.Exists(parentGitEntry) || File.Exists(parentGitEntry))
                {
                    return new TrackedFiles(
                        repositoryRoot,
                        [with(pathComparer)],
                        [with(pathComparer)],
                        gitAvailable: false,
                        gitProblem: new ToolProblem("SY-GIT", $"{repositoryRoot}: git could not resolve the work tree containing {ancestor.FullName}"));
                }
                ancestor = ancestor.Parent;
            }
            return Unavailable;
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_gitTimeout);
        string trackedOutput;
        try
        {
            trackedOutput = await GitChanges.RunGitAsync(repositoryRoot, _lsFilesArgs, hint: string.Empty, tempIndex: null, timeout.Token).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            return new TrackedFiles(
                repositoryRoot,
                [with(pathComparer)],
                [with(pathComparer)],
                gitAvailable: false,
                gitProblem: new ToolProblem("SY-GIT", $"{repositoryRoot}: git ls-files failed: {ex.Message}"));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new TrackedFiles(
                repositoryRoot,
                [with(pathComparer)],
                [with(pathComparer)],
                gitAvailable: false,
                gitProblem: new ToolProblem("SY-GIT", $"{repositoryRoot}: git ls-files timed out after {_gitTimeout}"));
        }

        // Second listing of the same run: the ignored files (see LoadIgnoredAsync).
        // It gets the caller's token and owns its timeout, so a slow ignored listing
        // fails closed (see LoadIgnoredAsync) instead of cancelling the whole run.
        return FromGitOutput(trackedOutput, repositoryRoot,
            await LoadIgnoredAsync(repositoryRoot, ct).ConfigureAwait(false));
    }

    // Loads the ignored-file set for the same run (`git ls-files --others --ignored
    // --exclude-standard --directory -z`). Fail closed per the SY-NOPOLICY
    // untracked-sources rule: when the call fails or times out, nothing is treated as
    // ignored, so every non-build-output compile file still counts (an ignore rule must
    // never silence a policy finding). The timeout is owned here and linked to `ct`: only
    // this listing's timeout maps to the empty set, a caller cancellation propagates.
    // The tracked set is unaffected: GitAvailable and GitProblem keep describing the
    // tracked listing only.
    private static async Task<HashSet<string>> LoadIgnoredAsync(string repositoryRoot, CancellationToken ct)
    {
        HashSet<string> ignored = [with(PathHelper.PathCaseComparerFor(repositoryRoot))];
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_gitTimeout);
        try
        {
            string ignoredOutput = await GitChanges.RunGitAsync(repositoryRoot, _lsFilesIgnoredArgs, hint: string.Empty, tempIndex: null, timeout.Token).ConfigureAwait(false);
            foreach (string rel in SplitNullSeparated(ignoredOutput))
            {
                ignored.Add(PathHelper.NormalizeAbsolute(PathHelper.CombineUnderRoot(repositoryRoot, rel)));
            }
        }
        catch (AffectedException)
        {
            ignored.Clear();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ignored.Clear();
        }

        return ignored;
    }

    internal static TrackedFiles FromGitOutput(string stdoutText, string repositoryRoot, HashSet<string>? ignored = null)
    {
        StringComparer pathComparer = PathHelper.PathCaseComparerFor(repositoryRoot);
        HashSet<string> tracked = [with(pathComparer)];
        foreach (string rel in SplitNullSeparated(stdoutText))
        {
            string combined = PathHelper.CombineUnderRoot(repositoryRoot, rel);
            tracked.Add(PathHelper.NormalizeAbsolute(combined));
        }
        return new TrackedFiles(repositoryRoot, tracked, ignored ?? [with(pathComparer)], gitAvailable: true, gitProblem: null);
    }

    public bool IsTracked(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _tracked.Contains(PathHelper.NormalizeAbsolute(path));
    }

    // True when git reports the path as ignored (`git ls-files --others --ignored
    // --exclude-standard --directory`). With --directory, ignored directories are
    // collected as single `dir/` entries, so a file inside an ignored directory matches
    // one of its ancestor directories instead of itself; the walk stops at the
    // repository root and never climbs above it. Fails closed: when git is unavailable
    // or the ignored listing failed, the set is empty and every path returns false, so
    // callers count the file as relevant instead of silencing it.
    public bool IsIgnored(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (_ignored.Count is 0)
        {
            return false;
        }

        string normalized = PathHelper.NormalizeAbsolute(path);
        if (_ignored.Contains(normalized))
        {
            return true;
        }

        string? directory = Path.GetDirectoryName(normalized);
        while (directory is not null && PathHelper.IsUnder(directory, _repositoryRoot))
        {
            if (_ignored.Contains(PathHelper.NormalizeAbsolute(directory) + "/"))
            {
                return true;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return false;
    }

    // True when at least one tracked file path is at or under `directory`. Used
    // by the build-files walk to decide whether a directory like .lean-worker
    // should be skipped (under --self-policy) or kept (per M4 review 5 finding 6:
    // the operator's own scratch dir must not pollute the self-check, but a tracked
    // file added under it must be scanned). The walk scans the filesystem, not the
    // tracked list, so the only way to know what's tracked inside a directory is
    // to enumerate the tracked set.
    public bool HasAnyTrackedUnder(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        if (_tracked.Count is 0)
        {
            return false;
        }

        string normalizedDirectory = PathHelper.NormalizeAbsolute(directory);
        foreach (string tracked in _tracked)
        {
            if (PathHelper.IsUnder(tracked, normalizedDirectory))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> SplitNullSeparated(string output)
    {
        if (string.IsNullOrEmpty(output))
        {
            yield break;
        }

        foreach (string part in output.Split('\0'))
        {
            if (!string.IsNullOrEmpty(part))
            {
                yield return part;
            }
        }
    }
}
