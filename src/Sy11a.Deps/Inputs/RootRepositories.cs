using System.Globalization;

namespace Sy11a.Deps.Inputs;

// The repositories under the `scan` roots (case 0011 R-063): the walk
// that finds every git repository under each `--root` and the grouping
// that answers one group per remote, so the scan reads each remote's
// default branch once however many checkouts of it sit on the machine.
// The walk never follows a link (a link is not a directory here) and
// never descends into a repository it found — nested repositories are
// the found repository's content, not scan targets — so the tree the
// OS bounds is the only bound the walk needs: no link, no cycle.
// Whatever the walk did not read is named in its not-checked lines
// (R-063 as amended, PR #1020): a symbolic link it did not follow, a
// repository inside another repository's tree, a second checkout of a
// remote it already has, and a directory it may not read — the last
// one noted and left alone, never fatal. The root the walk was asked
// for is the exception: a root it may not list at all is the run's
// refusal, for the same reason the rest is not fatal — a scan that
// read nothing of the tree it was asked for is a report nobody can
// trust.
internal static class RootRepositories
{
    // The cap of repositories one root's walk may find (R-063): each
    // found repository costs the run its own git processes and its own
    // head read, so a root pointed at a home directory — whose caches
    // and tool directories hold scattered `.git` folders — must refuse
    // rather than grind. The fleet's own roots hold first-party
    // repositories, two dozen on 2026-10-25; 256 is an order above
    // that scale and far under the per-repo caps of the head read
    // (`HeadProjects.MaxProjects`), and past it the run fails closed:
    // one problem naming the count and the cap, exit 2.
    public const int MaxRepositories = 256;

    // The discovery over every root, in the order the command line
    // gave them: each root is walked apart — the cap is a root's, not
    // the run's — and the groups are the answer across all of them, so
    // a repository two roots both contain is scanned once. A root that
    // is not a readable directory, or a segment of whose tree the walk
    // cannot read, is one problem naming it; the caller refuses the
    // run on it (SYV-USAGE, exit 2): a scan that silently missed part
    // of the tree it was asked for is a report nobody can trust. A
    // directory the walk may not READ — one it cannot enumerate
    // because the machine forbids it — is not that: it is noted and
    // left alone (R-063 as amended, PR #1020), and the document says
    // what the walk did not read. The root is the exception: a root
    // the walk may not list at all is that root's own problem and the
    // run's refusal, for the same reason — a scan that read nothing
    // of the tree it was asked for is a report nobody can trust.
    public static async Task<RootRepositoriesResult> DiscoverAsync(IReadOnlyList<string> roots, CancellationToken ct)
    {
        List<RepositoryGroup> groups = [];
        List<string> notChecked = [];
        foreach (string root in roots)
        {
            string? problem = await WalkRootAsync(root, groups, notChecked, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return RootRepositoriesResult.Refused(problem);
            }
        }

        return RootRepositoriesResult.Read(groups, notChecked);
    }

    // One root's walk, feeding the run's groups: the root itself is
    // judged first — a link is not a directory here either, so a root
    // that names one is not a readable directory, and a root whose
    // link state cannot be read is neither a link nor a plain
    // directory, so it is not walked either — and a root that is
    // itself a repository is found as one, whole: the walk does not
    // descend into it. The count is the root's own: past the cap the
    // walk stops and answers the one problem, never a half walk's
    // groups.
    private static async Task<string?> WalkRootAsync(
        string root,
        List<RepositoryGroup> groups,
        List<string> notChecked,
        CancellationToken ct)
    {
        string full = Path.GetFullPath(root);
        if (!Directory.Exists(full))
        {
            return $"--root must name an existing directory: {root}";
        }

        bool? link = IsLink(full, notChecked);
        if (link is true)
        {
            return $"--root must name an existing directory: {root}";
        }

        if (link is null)
        {
            return $"--root must name a directory that can be read: {root}";
        }

        Found found = new();
        return IsRepository(full)
            ? await FoundRepositoryAsync(full, groups, found, notChecked, ct).ConfigureAwait(false)
            : await WalkAsync(full, groups, found, notChecked, isRoot: true, ct).ConfigureAwait(false);
    }

    // The walk itself: this directory's entries in ordinal order — the
    // order decides which checkout of a remote is the first, so it is
    // the OS's tree, not the file system's mood — with a repository
    // answered the moment it is found (the walk does not descend into
    // it) and every other subdirectory walked the same way. A
    // directory the walk cannot enumerate because the machine forbids
    // it is noted and left alone; any other failure to read it is a
    // problem of the root that was named, not a subtree skipped in
    // silence. The root itself is the exception: a root the walk
    // cannot enumerate is the run's refusal, for a scan that read
    // nothing of the tree it was asked for is a report nobody can
    // trust.
    private static async Task<string?> WalkAsync(
        string directory,
        List<RepositoryGroup> groups,
        Found found,
        List<string> notChecked,
        bool isRoot,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        string[] subdirectories;
        try
        {
            subdirectories = Directory.GetDirectories(directory);
        }
        catch (UnauthorizedAccessException)
        {
            if (isRoot)
            {
                return $"the directory {directory} could not be read: permission denied";
            }

            notChecked.Add(PermissionDenied(directory));
            return null;
        }
        catch (IOException ex)
        {
            return $"the directory {directory} could not be read: {ex.Message}";
        }

        Array.Sort(subdirectories, StringComparer.Ordinal);
        foreach (string path in subdirectories)
        {
            string? problem = await VisitAsync(path, groups, found, notChecked, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return problem;
            }
        }

        return null;
    }

    // One entry of the walk: a link is not followed, a repository is
    // found and answered whole — the walk does not descend into it —
    // and every other directory is walked the same way. A path whose
    // link state cannot be read is neither walked nor taken for a
    // plain directory, and the note says why.
    private static async Task<string?> VisitAsync(
        string path,
        List<RepositoryGroup> groups,
        Found found,
        List<string> notChecked,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool? link = IsLink(path, notChecked);
        if (link is null)
        {
            return null;
        }

        if (link is true)
        {
            notChecked.Add(Linked(path));
            return null;
        }

        if (IsRepository(path))
        {
            return await FoundRepositoryAsync(path, groups, found, notChecked, ct).ConfigureAwait(false);
        }

        return await WalkAsync(path, groups, found, notChecked, isRoot: false, ct).ConfigureAwait(false);
    }

    // One found repository, answered whole: it counts against the
    // root's cap first — past the cap the walk stops and answers the
    // one problem, never a half walk's groups — then joins the groups
    // under its remote's key and names its tree's own repositories in
    // the not-checked lines, for the walk does not descend into a
    // repository it found. The answer is null once the repository is
    // answered.
    private static async Task<string?> FoundRepositoryAsync(
        string path,
        List<RepositoryGroup> groups,
        Found found,
        List<string> notChecked,
        CancellationToken ct)
    {
        if (!found.Take())
        {
            return CapProblem();
        }

        string key = await RemoteKeyOfAsync(path, ct).ConfigureAwait(false);
        AddGroup(groups, notChecked, key, path);
        NoteNested(path, notChecked);
        return null;
    }

    // The problem of a root past the cap: one line naming the count
    // the walk had reached and the cap itself, the shape the head
    // read's own cap refusals keep.
    private static string CapProblem()
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"--root holds more than {MaxRepositories} repositories (at least {MaxRepositories + 1}); refusing to scan a tree that large");
    }

    // One found repository joins the groups: the first checkout of a
    // key is the one the group is scanned through, and every later one
    // — another clone, another worktree — is the same remote's content,
    // answered already. The later one is named in the not-checked
    // lines (R-063 as amended, PR #1020): the remote it belongs to and
    // the path that was not read.
    private static void AddGroup(
        List<RepositoryGroup> groups,
        List<string> notChecked,
        string key,
        string checkout)
    {
        foreach (RepositoryGroup group in groups)
        {
            if (string.Equals(group.Key, key, StringComparison.Ordinal))
            {
                notChecked.Add(SecondCheckout(checkout, key, group.Checkout));
                return;
            }
        }

        groups.Add(new RepositoryGroup(key, checkout));
    }

    // The repositories inside one found repository's tree: the walk
    // does not descend into a repository it found, so a repository
    // that sits in that tree is not scanned, and the document says so
    // (R-063 as amended, PR #1020). The look is one level deep: a
    // repository inside another repository's tree is a submodule or a
    // vendored clone, and both sit beside the tree's own directories.
    // The repository's own git directory is not one of them, though it
    // has the bare shape of a repository. A tree the machine forbids
    // the read of is noted, never fatal: the run goes on over the rest
    // of the roots.
    private static void NoteNested(string repository, List<string> notChecked)
    {
        string[] children;
        try
        {
            children = Directory.GetDirectories(repository);
        }
        catch (UnauthorizedAccessException)
        {
            notChecked.Add(PermissionDenied(repository));
            return;
        }
        catch (IOException ex)
        {
            notChecked.Add(Unreadable(repository, ex.Message));
            return;
        }

        Array.Sort(children, StringComparer.Ordinal);
        foreach (string child in children)
        {
            if (IsGitDirectory(child) || IsLink(child, notChecked) is not false || !IsRepository(child))
            {
                continue;
            }

            notChecked.Add(NestedRepository(child));
        }
    }

    // The not-checked lines of the walk (R-063 as amended, PR #1020):
    // each names the kind of what the walk did not read and the path it
    // sits at, in the shape the report's own not-checked lines wear —
    // the path, then what it means.

    // A symbolic link: the walk never follows one, so the tree it names
    // is not walked at all.
    private static string Linked(string path)
        => $"{path}: a symbolic link; the walk did not follow it";

    // A repository inside another repository's tree: the walk does not
    // descend into a repository it found, so this one is not scanned.
    private static string NestedRepository(string path)
        => $"{path}: a repository inside another repository's tree; the walk did not descend into it";

    // A second checkout of one remote: the remote is scanned once,
    // through its first checkout, so this one is not read.
    private static string SecondCheckout(string path, string remote, string first)
        => $"{path}: another checkout of {remote}; the remote was scanned through {first}";

    // A directory the machine forbids the walk to read: noted, never
    // fatal — the run goes on over the rest of the tree.
    private static string PermissionDenied(string path)
        => $"{path}: permission denied; the walk did not descend into it";

    // A directory the walk could not read for any other reason: noted
    // too, and never fatal — the run goes on over the rest of the tree,
    // and the line says what the read said.
    private static string Unreadable(string path, string reason)
        => $"{path}: the directory could not be read: {reason}; the walk did not descend into it";

    // Whether a directory is a git repository (R-063): a `.git` entry —
    // a directory of a normal checkout or the file a linked worktree
    // writes — makes one, and so does the bare shape, `HEAD` with
    // `objects` and `refs` beside it and no `.git`. Anything else is
    // the tree's own content, walked on through.
    private static bool IsRepository(string directory)
    {
        string git = Path.Combine(directory, ".git");
        if (Directory.Exists(git) || File.Exists(git))
        {
            return true;
        }

        return File.Exists(Path.Combine(directory, "HEAD"))
            && Directory.Exists(Path.Combine(directory, "objects"))
            && Directory.Exists(Path.Combine(directory, "refs"));
    }

    // The group key of one found repository: the `origin` remote's url
    // as git itself resolves it — `remote get-url` answers the url
    // after the config's insteadOf rewrites, the identity the fleet's
    // remotes share across clones and worktrees — normalised by
    // `RemoteIdentity`, so the key carries no credential and spells one
    // remote one way however the clones spell it. A repository with no
    // `origin` — git answered no such remote, or git could not be
    // asked at all — is keyed by its absolute git dir: a key of its
    // own, honest about sharing nothing. Both reads go through the
    // gate's runner (R-005), and a git that fails is an answer, not an
    // exception: the fallback key names the checkout as it stands.
    private static async Task<string> RemoteKeyOfAsync(string checkout, CancellationToken ct)
    {
        string url = await LocalAnswerAsync(checkout, ["remote", "get-url", "origin"], ct).ConfigureAwait(false);
        if (url.Length > 0)
        {
            return RemoteIdentity.Normalize(url);
        }

        string gitDir = await LocalAnswerAsync(checkout, ["rev-parse", "--absolute-git-dir"], ct).ConfigureAwait(false);
        return gitDir.Length > 0 ? gitDir : Path.GetFullPath(checkout);
    }

    // One read-only git answer of the key reads: the trimmed first
    // line when git exited 0 and answered one — the reads are one-line
    // answers, and whatever followed one cannot change it — the empty
    // string for every other end: no such remote, a git that failed,
    // a command the runner refuses.
    private static async Task<string> LocalAnswerAsync(string checkout, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        GitResult run;
        try
        {
            run = await GitRunner.RunAsync(checkout, arguments, allowFetch: false, deadline: null, ct).ConfigureAwait(false);
        }
        catch (GitCommandRefusedException)
        {
            return string.Empty;
        }

        return run.ExitCode is 0 ? FirstLine(run.StandardOutput) : string.Empty;
    }

    // The first line of git's answer, trimmed.
    private static string FirstLine(string text)
        => text.Split('\n', 2)[0].Trim();

    // The count of repositories one root's walk has found, capped at
    // `MaxRepositories`: a class because the walk is async and its
    // count travels through it — the shape of `HeadProjects`' own
    // capped counters. `Take` counts a repository when the answer is
    // true; false past the cap, and the count is taken only then.
    private sealed class Found
    {
        private int _count;

        public bool Take()
        {
            if (_count >= MaxRepositories)
            {
                return false;
            }

            _count++;
            return true;
        }
    }

    // Whether a path is a symbolic link: the walk never follows one
    // (R-063), so a link names neither a repository nor a subtree —
    // `Directory.Exists` would follow it, `LinkTarget` does not. The
    // file system may refuse to tell: a path whose link state cannot
    // be read is no link and no plain directory either, so the answer
    // is null — the path is not walked, and the note says why.
    private static bool? IsLink(string path, List<string> notChecked)
    {
        try
        {
            return new DirectoryInfo(path).LinkTarget is not null;
        }
        catch (UnauthorizedAccessException)
        {
            notChecked.Add(PermissionDenied(path));
            return null;
        }
        catch (IOException ex)
        {
            notChecked.Add(Unreadable(path, ex.Message));
            return null;
        }
    }

    // Whether a path is a repository's own git directory: the walk
    // looks for repositories inside a repository's tree, and the git
    // directory itself has the bare shape of one — it is the tree's
    // own bookkeeping, not a repository of its own.
    private static bool IsGitDirectory(string path)
        => string.Equals(Path.GetFileName(path), ".git", StringComparison.Ordinal);
}
