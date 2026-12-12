using System.Globalization;
using System.Runtime.InteropServices;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Cli;

// The paths the repository pin holds (#1419, RepositoryPin), repository-
// relative with `/` separators. In a git repository: every entry git lists
// in the working tree (`git ls-files --cached --others --exclude-standard`),
// tracked plus untracked and not ignored - the tree the gate judges, without
// the build output and the run output an ignore rule names, which other
// steps may write while the load runs. Every listed entry that exists as
// anything is kept: a file, a directory, or a link (a tracked link to a
// directory too, whose target the fingerprint records; the plain listing of
// GitChanges keeps files only and would drop it). An entry is dropped only
// when its own read (lstat, keeping the errno) says it is gone - ENOENT or
// ENOTDIR, a file deleted or a directory of its way replaced by a file; any
// other failure (EACCES under a directory the process cannot search, ...)
// refuses the pin in RepositoryPin's words (#1419): File.Exists read such
// an entry as gone, so a tracked file under an unsearchable directory was
// left out of the pin, and the sandboxed code could rewrite it unseen. A
// tracked gitlink (mode
// 160000, a submodule) refuses the pin: the submodule's tree is a second
// repository the listing does not enter, so the gate cannot hold it to the
// pin, and the narrower answer is to refuse rather than pin that tree too.
// An UNTRACKED entry with a bin or obj path segment is left out, as the walk
// below skips those directories: in a repository with no ignore rule for
// them they hold the restore's and the build's outputs (project.assets.json,
// *.nuget.g.props, ...), which the steps under the pin rewrite on every run,
// so pinning them would refuse an ordinary consumer. The build regenerates
// those outputs and they are no committed state; what is left open is the
// pin's general residual, new files and what the sandboxed evaluation
// chooses to list (#1369 Q4), named in RepositoryPin. A TRACKED file under
// bin/ or obj/ is committed state and stays pinned.
// In a directory that is no repository
// (the target resolution's lexical fallback root): every entry below it
// that is no directory, links included and never followed into, skipping
// the .git, bin and obj directories as the jscpd source list does. The skip
// is by name at any depth, so a hand-written Compile source in such a
// directory (src/obj/Hand.cs) is not pinned outside git; decision 0009
// names it. A git probe that refused, or a listing that failed (a --stage
// entry that does not parse included), is the refusal text: the pin cannot
// be taken.
internal static class RepositoryPinFiles
{
    // The mode git stages a gitlink (a submodule's commit) under, with the
    // space that ends it in the `--stage` listing.
    private const string GitlinkModePrefix = "160000 ";

    // What the UTF-8 decoding of the listing puts for bytes that are no
    // valid UTF-8.
    private const char ReplacementCharacter = '\uFFFD';

    // The name of this read in a limitation's wording.
    private const string Check = "the repository pin's listing";

    public static async Task<(IReadOnlyList<string> Paths, string? Refusal)> ListAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(repositoryRoot);
        if (probe.Refusal is { } refused)
        {
            return ([], refused);
        }

        if (probe.Root is null)
        {
            try
            {
                return (Walk(repositoryRoot, cancellationToken), null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return ([], ex.Message);
            }
        }

        try
        {
            return await ListGitAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            return ([], ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ([], ex.Message);
        }
    }

    private static async Task<(IReadOnlyList<string> Paths, string? Refusal)> ListGitAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        string staged = await GitChanges.RunGitAsync(repositoryRoot, ["ls-files", "-z", "--stage"], hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
        (HashSet<string> tracked, string? gitlink) = ReadStage(staged);
        if (gitlink is not null)
        {
            return ([], $"{gitlink} is a submodule (a gitlink), whose tree the pin cannot hold");
        }

        string listed = await GitChanges.RunGitAsync(repositoryRoot, ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
        return Select(repositoryRoot, listed.Split('\0', StringSplitOptions.RemoveEmptyEntries), tracked, static fullPath => Presence(fullPath));
    }

    // The pinned paths of the listing's entries (#1419), the decision per
    // entry kept apart from git and the disk so the small tier drives every
    // branch: `probe` answers whether the full path of an entry names
    // anything (Presence in production): There with no Unreadable is
    // present and kept, neither is gone and dropped, an Unreadable reason
    // refuses the pin. An entry repeated or empty is skipped, and so is an
    // untracked entry under bin/ or obj/ (the class comment); a name that
    // is no valid UTF-8 refuses before the probe runs. The first refusal
    // ends the listing.
    internal static (IReadOnlyList<string> Paths, string? Refusal) Select(
        string repositoryRoot,
        IEnumerable<string> listed,
        IReadOnlySet<string> tracked,
        Func<string, (bool There, string? Unreadable)> probe)
    {
        ArgumentNullException.ThrowIfNull(listed);
        ArgumentNullException.ThrowIfNull(tracked);
        ArgumentNullException.ThrowIfNull(probe);

        List<string> paths = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string entry in listed)
        {
            string path = entry.TrimEnd('/');
            if (Skipped(path, seen, tracked))
            {
                continue;
            }

            (bool keep, string? refusal) = Judge(repositoryRoot, path, probe);
            if (refusal is not null)
            {
                return ([], refusal);
            }

            if (keep)
            {
                paths.Add(path);
            }
        }

        return (paths, null);
    }

    // Whether an entry is left out without a probe: empty, seen before, or
    // an untracked one under bin/ or obj/.
    private static bool Skipped(string path, HashSet<string> seen, IReadOnlySet<string> tracked)
        => path.Length is 0 || !seen.Add(path) || (!tracked.Contains(path) && IsBuildOutput(path));

    // One entry: kept when the probe finds it, dropped when it is gone, the
    // refusal in RepositoryPin's words otherwise.
    private static (bool Keep, string? Refusal) Judge(string repositoryRoot, string path, Func<string, (bool There, string? Unreadable)> probe)
    {
        if (path.Contains(ReplacementCharacter, StringComparison.Ordinal))
        {
            // The listing is decoded as UTF-8: a name that is not valid
            // UTF-8 reads back with U+FFFD, names no file on disk, and its
            // lstat answers ENOENT - the entry would be dropped as gone
            // and its bytes never pinned (#1419 review minor 5). Refused
            // instead; a name that holds a real U+FFFD is refused with it,
            // fail closed.
            return (false, $"{path} cannot be read or stat'ed: its name is not valid UTF-8 (#1419)");
        }

        (bool there, string? unreadable) = probe(PathHelper.CombineUnderRoot(repositoryRoot, path));

        // Not gone and not read: the entry would pin nothing (#1419).
        return unreadable is null ? (there, null) : (false, $"{path} cannot be read or stat'ed: {unreadable}");
    }

    // The tracked paths of `git ls-files -z --stage` output ("<mode>
    // <object> <stage>\t<path>" per entry), and the path of the first
    // gitlink among them, or null.
    private static (HashSet<string> Tracked, string? Gitlink) ReadStage(string staged)
    {
        HashSet<string> tracked = [with(StringComparer.Ordinal)];
        string? gitlink = null;
        foreach (string entry in staged.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int tab = entry.IndexOf('\t', StringComparison.Ordinal);
            if (tab <= 0 || tab == entry.Length - 1)
            {
                // An entry without the "<mode> <object> <stage>\t<path>"
                // shape is not understood, and what is not understood
                // refuses the pin (ListAsync) instead of leaving a path out.
                throw new InvalidDataException($"git ls-files --stage gave an entry that does not parse: {entry}");
            }

            string path = entry[(tab + 1)..];
            _ = tracked.Add(path);
            if (gitlink is null && entry.StartsWith(GitlinkModePrefix, StringComparison.Ordinal))
            {
                gitlink = path;
            }
        }

        return (tracked, gitlink);
    }

    // Whether a repository-relative path has a bin or obj segment.
    private static bool IsBuildOutput(string path)
        => path.Split('/').Any(static segment => segment is "bin" or "obj");

    // Whether the path names anything: a file, a directory, or a link (a
    // dangling one included, its target is still pinned), read without
    // following a link at it. Not there only for a gone answer; a read that
    // failed otherwise is the reason, with There false (#1419). On Linux the
    // read is the gate's own errno-keeping lstat (UnixStat.IsGoneErrno names
    // the gone errnos); on a host where it cannot run (no sandbox runs there,
    // RepositoryPin) it is File.GetAttributes, which does not follow the link
    // and throws on a failed read instead of answering false as File.Exists
    // does: only FileNotFound and DirectoryNotFound are gone.
    private static (bool There, string? Unreadable) Presence(string fullPath)
    {
        if (UnixStat.HostLimitation(Check) is not null)
        {
            return PresenceByAttributes(fullPath);
        }

        try
        {
            if (UnixStat.TryLStatModeKeepingErrno(fullPath, out int errno) is not null)
            {
                return (true, null);
            }

            return UnixStat.IsGoneErrno(errno)
                ? (false, null)
                : (false, $"lstat failed with errno {errno.ToString(CultureInfo.InvariantCulture)}: {Marshal.GetPInvokeErrorMessage(errno)}");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return (false, UnixStat.MissingExportLimitation(Check));
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            return (false, UnixStat.InteropFailureLimitation(Check, ex));
        }
    }

    private static (bool There, string? Unreadable) PresenceByAttributes(string fullPath)
    {
        try
        {
            _ = File.GetAttributes(fullPath);
            return (true, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, ex.Message);
        }
    }

    private static List<string> Walk(string repositoryRoot, CancellationToken cancellationToken)
    {
        List<string> paths = [];
        Stack<DirectoryInfo> pending = new([new DirectoryInfo(repositoryRoot)]);
        while (pending.TryPop(out DirectoryInfo? directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo { LinkTarget: null } child)
                {
                    if (child.Name is not (".git" or "bin" or "obj"))
                    {
                        pending.Push(child);
                    }

                    continue;
                }

                paths.Add(Path.GetRelativePath(repositoryRoot, entry.FullName).Replace(Path.DirectorySeparatorChar, '/'));
            }
        }

        return paths;
    }
}
