using System.IO.Enumeration;

namespace Sy11a.Gate;

public static class PathHelper
{
    // The one wording of why a path cannot be resolved (ResolveFinal returned null), shared by every refusal message.
    public const string UnresolvableReason = "a link cycle, a chain of more than 40 links, or access denied on a link";

    // Whether `path` equals `root` or lies under it (root + separator
    // prefix), compared with the given comparison. The one shape behind the
    // sandbox argument builder (ordinal, Linux only) and the plan's
    // Sy11a.Lint.Check.BuildSandboxPlan.PathEqualsOrUnder (the trust roots'
    // comparison): Sy11a.Lint references this project, so the shared code
    // lives here and each caller passes its own comparison. An empty root or
    // path is never contained. Public since #1485: sy11a-test's small-tier
    // sandbox judges its closed home mounts with it.
    public static bool EqualsOrUnder(string path, string? root, StringComparison comparison)
    {
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path))
        {
            return false;
        }

        return string.Equals(path, root, comparison)
            || path.StartsWith(
                root.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal) ? root : root + Path.DirectorySeparatorChar,
                comparison);
    }

    // The case rule of a repository's paths, read from the repository
    // itself and not from the running OS (#1246 follow-up, opus batch
    // 92985711 minor 4): git's own core.ignorecase, asked once per
    // repository root through the gate's git process helpers
    // (GitPathCase). OrdinalIgnoreCase only where git says the
    // repository folds the case of a path (its default on Windows and
    // macOS, or an explicit setting on a volume mounted so); an unset
    // key, a `false` and a git that could not answer leave the rule
    // Ordinal, so two paths that differ only in case are never folded
    // into one entry or one file by accident. One rule for every
    // repository-path lookup that decides whether two spellings name one
    // file — the tracked and ignored listings, the change's per-file
    // map, the import widening — so a path spelled with another case is
    // neither a second entry nor a miss where the repository folds case.
    public static StringComparison PathCaseComparisonFor(string repositoryRoot)
        => GitProcess.GitPathCase.Comparison(repositoryRoot);

    // The same rule as PathCaseComparisonFor for the dictionaries and sets
    // keyed by path (a StringComparer for the constructors that take one).
    public static StringComparer PathCaseComparerFor(string repositoryRoot)
        => GitProcess.GitPathCase.Comparer(repositoryRoot);

    public static string ToRepoRelative(string absolutePath, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(absolutePath);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        string rooted = NormalizeAbsolute(absolutePath);
        string rootedRoot = NormalizeRoot(repositoryRoot);
        if (rooted.StartsWith(rootedRoot, PathComparison))
        {
            return rooted[rootedRoot.Length..];
        }

        return rooted;
    }

    // The path or pattern, repository relative: the repository root's prefix
    // removed and the '.' and '..' segments collapsed. The collapse is lexical
    // and not Path.GetFullPath's, because a pattern (a path with a wildcard) is
    // no path the file system can resolve, and the declared repository reads
    // are patterns as often as files.
    public static string ToRepoRelativePattern(string path, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string folded = FoldSeparatorsOnWindows(path);
        bool rooted = folded.StartsWith('/', StringComparison.Ordinal);
        List<string> collapsed = [];
        foreach (string segment in folded.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is ".")
            {
                continue;
            }

            if (segment is ".." && collapsed.Count > 0 && collapsed[^1] is not "..")
            {
                collapsed.RemoveAt(collapsed.Count - 1);
                continue;
            }

            collapsed.Add(segment);
        }

        string joined = (rooted ? "/" : string.Empty) + string.Join('/', collapsed);
        string root = NormalizeRoot(repositoryRoot);
        if (joined.StartsWith(root, PathComparison))
        {
            return joined[root.Length..];
        }

        return joined;
    }

    // One path segment against another name: the file system's own
    // simple-expression match ('*' and '?'), ordinal. The name is the one the
    // pattern names; a pattern with no wildcard names exactly one name.
    public static bool MatchesSegment(string pattern, string name)
        => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: false);

    // Two path segments match when either one, read as a pattern, matches the
    // other: a wildcard on either side matches the other side, so a pattern
    // matches the name it names and a name matches the pattern that names it.
    public static bool SegmentsMatch(string left, string right)
        => MatchesSegment(left, right) || MatchesSegment(right, left);

    // The declared path or pattern, repository relative: an absolute path as
    // it is, a path relative to the project's directory (the spelling an
    // Include has) against the project directory. Empty when the path is
    // outside the repository: it names no repository file.
    public static string ToRepoRelativeDeclaration(string declaration, string projectPath, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(projectPath);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string path = declaration;
        if (!IsAbsolutePath(path))
        {
            string projectDirectory = Path.GetDirectoryName(projectPath) ?? string.Empty;
            path = Path.Combine(projectDirectory, path);
        }

        string relative = ToRepoRelativePattern(path, repositoryRoot);
        return IsAbsolutePath(relative) ? string.Empty : relative;
    }

    public static string MakeRepoRelative(string input, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        string local;
        if (input.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                local = new Uri(input).LocalPath;
            }
            catch (UriFormatException)
            {
                local = input;
            }
        }
        else
        {
            local = input;
        }
        return ToRepoRelative(local, repositoryRoot);
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static Uri RootToFileUri(string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        string rooted = NormalizeRoot(repositoryRoot);
        return new Uri(rooted);
    }

    public static Uri PathToFileUri(string absolutePath)
    {
        ArgumentNullException.ThrowIfNull(absolutePath);
        string normalized = NormalizeAbsolute(absolutePath);
        return new Uri(normalized);
    }

    public static bool IsAbsolutePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        if (path[0] is '/' or '\\')
        {
            return true;
        }

        return path.Length >= 2 && path[1] == ':';
    }

    public static string CombineUnderRoot(string repositoryRoot, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(relativePath);
        string rootedRoot = NormalizeAbsolute(repositoryRoot);
        string rel = relativePath.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(rootedRoot, rel);
    }

    public static bool IsUnder(string absolutePath, string directory)
    {
        ArgumentNullException.ThrowIfNull(absolutePath);
        ArgumentNullException.ThrowIfNull(directory);
        string rooted = NormalizeAbsolute(absolutePath);
        string rootedRoot = NormalizeRoot(directory);
        return rooted.StartsWith(rootedRoot, PathComparison);
    }

    // Per M4 fix 14 item 2: compare two absolute paths with the OS-default casing rule
    // (case-sensitive on Linux/macOS, case-insensitive on Windows). Both sides go
    // through NormalizeAbsolute first - the forward-slash absolute form on Windows,
    // where `\\` is folded into `/`; the OS-native absolute form on Unix, where a
    // backslash is an ordinary file-name character and is kept (#841) - so the
    // comparison is purely a string equality test on the canonical representation.
    public static bool PathsEqual(string absolutePath, string otherAbsolutePath)
    {
        ArgumentNullException.ThrowIfNull(absolutePath);
        ArgumentNullException.ThrowIfNull(otherAbsolutePath);
        return string.Equals(
            NormalizeAbsolute(absolutePath),
            NormalizeAbsolute(otherAbsolutePath),
            PathComparison);
    }

    // Fold `\\` into `/` on Windows only: on Unix a backslash is an ordinary
    // file-name character, so folding it would make `packages\id\X.dll` (a
    // different file) equal the trusted `packages/id/X.dll` (#841).
    public static string NormalizeAbsolute(string path) =>
        FoldSeparatorsOnWindows(FullPathKeepingNames(path));

    // Path.GetFullPath with the backslashes kept: on Unix a backslash is part of a
    // file name, so the walk's segments must not split on it.
    private static string FullPathKeepingNames(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (ArgumentException) { return path; }
        catch (PathTooLongException) { return path; }
        catch (NotSupportedException) { return path; }
        catch (System.Security.SecurityException) { return path; }
    }

    // Per M4 fix 7 finding 2: a recorded path (analyzer, config, package dir, trust
    // root) is built from MSBuild's %(FullPath), which is absolute with no `.` or
    // `..` segments. A path that contains one is consumer-controlled and untrusted: a
    // build-file line could otherwise set Sy11aAnalyzersPackageDir to
    // `<packagesRoot>/../etc/...` and have the trust check look at the normalised
    // result. Per #841: on Unix a backslash is an ordinary file-name character,
    // never a separator, so a raw spelling that holds `\` names a different file
    // from the one its folded form names and is untrusted for the same reason. The
    // check runs on the raw path, before any normalisation; backslash and forward
    // slash are both segment separators on Windows only. A relative segment is
    // reported first, so a caller that tolerates a backslash (on Unix a file name
    // may hold `\`) still refuses `..`. The empty path reports
    // None/false (the caller should treat an empty path as untrusted separately).
    public static bool TryFindUntrustedSpelling(string path, out UntrustedSpelling reason)
    {
        if (string.IsNullOrEmpty(path))
        {
            reason = UntrustedSpelling.None;
            return false;
        }

        string folded = FoldSeparatorsOnWindows(path);
        foreach (string segment in folded.Split('/'))
        {
            if (segment is "." or "..")
            {
                reason = UntrustedSpelling.RelativeSegment;
                return true;
            }
        }

        if (!OperatingSystem.IsWindows() && path.Contains('\\', StringComparison.Ordinal))
        {
            reason = UntrustedSpelling.Backslash;
            return true;
        }

        reason = UntrustedSpelling.None;
        return false;
    }

    // for callers that need only the verdict.
    public static bool HasUntrustedSpelling(string path) => TryFindUntrustedSpelling(path, out _);

    // `None` must not reach here: it would render as "" and a message would read
    // "path '' ;". The discard arm covers `None` and any undefined value alike.
    public static string DescribeUntrustedSpelling(UntrustedSpelling reason)
    {
        return reason switch
        {
            UntrustedSpelling.RelativeSegment => "contains a '.' or '..' segment",
            UntrustedSpelling.Backslash => "contains '\\', which is not a path separator on this platform",
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, message: null),
        };
    }

    // The Linux kernel's limit on symlink resolutions in one path lookup
    // (MAXSYMLINKS): a chain longer than that cannot be opened by the OS
    // either, so at this limit the path is unresolvable and ResolveFinal
    // returns null.
    private const int MaxLinkHops = 40;

    // NAME_MAX on Linux: 255 UTF-8 bytes per '/'-separated path component.
    private const int MaxNameBytes = 255;

    // Resolve symlinks on each existing ancestor of `path`, then return the full real path
    // (final target) with forward slashes (a `\` stays part of a name on Unix, #841). The walk is realpath's: ONE link hop at a
    // time, `..` applied to the resolved prefix (after every link on it), the way the
    // kernel walks a path. `ResolveLinkTarget(returnFinalTarget: true)` must not be
    // used here: .NET would follow the rest of the chain itself and combine each
    // relative target with the link's directory LEXICALLY (`Path.GetFullPath`
    // collapses `..` before the target's directories are resolved) - `/r/l ->
    // sub/../x` with `/r/sub -> /elsewhere/deep` would read as `/r/x`, while the
    // kernel resolves `/r/sub/..` to `/elsewhere` and opens `/elsewhere/x`; a trust
    // check could be fooled by that difference. Instead each hop restarts the walk
    // on the raw target's own segments followed by the segments not walked yet, so a
    // target can itself contain links (`/ws -> /home/u/repo` with `/home ->
    // /var/home` resolves to `/var/home/u/repo`) and every directory of the target
    // is checked for links too. Returns null when the walk cannot be trusted to
    // finish: a link cycle (a one-hop read never meets the OS's ELOOP; a cycle shows
    // up as more than MaxLinkHops link hops), more than MaxLinkHops link hops, or an
    // existing link that cannot be read (IO error, access denied, unsupported). Null
    // means untrusted: callers must treat it as outside every root or an error,
    // never falling back to the path as spelled - a path that really points
    // elsewhere must not look like its spelling to a trust check. A path that is not
    // a link, a missing path or missing ancestors, and a dangling link (`LinkTarget`
    // names the missing target without following it) resolve to a non-null path
    // exactly as before; the empty path still returns "" (the full-path
    // result). Used before any trust check: a CI-prepared NUGET_PACKAGES folder can
    // contain `<id>` -> `$GITHUB_WORKSPACE/evil` and the lint would otherwise trust
    // a foreign location. On Windows, junctions and directory symlinks are both
    // reparse points and both resolve here. Per M4 fix 7 finding 2: callers must
    // reject a path for which TryFindUntrustedSpelling returns true BEFORE calling
    // this; NormalizeAbsolute collapses such segments lexically, and the trust
    // decision must not rely on the collapsed result - or refuse an untrusted
    // spelling of the result, as TrustRoots.ResolvedPlain/ResolvedOutside do.
    public static string? ResolveFinal(string path) => ResolveFinalCore(path, linkHops: null);

    // The same walk, recording each link it follows (#1379): the link's own
    // place, spelled on the real path of its parent (the walk's resolved
    // prefix), in the order the walk meets them. A caller that must know
    // whether a link on the way could be repointed (one inside a writable
    // sandbox root) reads them; the result is ResolveFinal's.
    internal static string? ResolveFinalRecordingLinks(string path, ICollection<string> linkHops)
    {
        ArgumentNullException.ThrowIfNull(linkHops);
        return ResolveFinalCore(path, linkHops);
    }

    private static string? ResolveFinalCore(string path, ICollection<string>? linkHops)
    {
        string normalized = NormalizeAbsolute(path);
        if (string.IsNullOrEmpty(normalized))
        {
            return normalized;
        }

        // The segments still to walk: the path's own at first; when a segment resolves
        // to a link target, the target's segments are queued in front of the segments
        // not walked yet, so the target's directories are walked first (`/ws/x` with
        // `/ws -> /a/b` walks `a, b, x`). `.` and `..` segments reach the queue only
        // from a link's target (the input is normalised); `..` is taken against the
        // already-resolved prefix, never lexically over the spelling.
        Queue<string> pending = new(normalized.Split('/', StringSplitOptions.RemoveEmptyEntries));
        string current = RootSeed(normalized);
        int linkHopCount = 0;
        while (pending.Count > 0)
        {
            string segment = pending.Dequeue();
            if (segment is "." or "")
            {
                continue;
            }

            if (segment is "..")
            {
                current = ParentOf(current);
                continue;
            }

            current = AppendSegment(current, segment);
            LinkTargetKind kind = TryResolveLinkTarget(current, out string target);
            if (kind is LinkTargetKind.Failed)
            {
                return null;
            }

            if (kind is LinkTargetKind.NotALink)
            {
                continue;
            }

            if (linkHopCount >= MaxLinkHops)
            {
                return null;
            }

            linkHopCount++;
            linkHops?.Add(current);
            (current, pending) = FollowLink(current, target, pending);
        }

        return current;
    }

    // Fold '\' into '/' only on Windows; on Unix a backslash is an ordinary file-name character, never a separator (#841).
    public static string FoldSeparatorsOnWindows(string path) =>
        OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;

    // Split into non-empty '/' segments, folding '\' only where it is a separator (#841).
    public static string[] SplitSegments(string path) =>
        FoldSeparatorsOnWindows(path).Split('/', StringSplitOptions.RemoveEmptyEntries);

    // One followed hop (counting the hop is the caller's): `linkPath` is the link's
    // resolved place, `rawTarget` the target exactly as the link names it. A rooted
    // target (on Windows a drive or UNC root) restarts the walk at the target's root
    // seed; a relative target restarts at the link's parent - the resolved prefix
    // without the link's own segment, which is where the kernel takes a relative
    // target from. Either way the target's segments, split on both separators on
    // Windows and on '/' only on Unix - there a backslash is part of a name, as
    // the kernel reads it - go in front of the segments not walked yet.
    private static (string Current, Queue<string> Pending) FollowLink(string linkPath, string rawTarget, Queue<string> pending)
    {
        string resolved = FoldSeparatorsOnWindows(rawTarget);
        // Rooted, not absolute: the root is asked for (Path.GetPathRoot), not for a fully
        // qualified path (#1118); the leading '/' covers the Unix root itself.
        string current = !string.IsNullOrEmpty(Path.GetPathRoot(rawTarget)) || rawTarget.StartsWith('/', StringComparison.Ordinal)
            ? RootSeed(resolved)
            : ParentOf(linkPath);
        return (current, PushFront(pending, SplitSegments(rawTarget)));
    }

    // One queue holding `segments` first and the segments not walked yet behind
    // them: the target's directories are walked (and checked for links) before the
    // walk goes on with what followed the link.
    private static Queue<string> PushFront(Queue<string> pending, string[] segments)
    {
        Queue<string> merged = new(segments);
        while (pending.Count > 0)
        {
            merged.Enqueue(pending.Dequeue());
        }

        return merged;
    }

    // The resolved prefix one directory up: without its last segment. The root seed
    // is its own parent, so a `..` from a link's target never climbs above the root.
    private static string ParentOf(string current)
    {
        int cut = current.LastIndexOf('/', StringComparison.Ordinal);
        if (cut < 0)
        {
            return string.Empty;
        }

        if (cut is 0)
        {
            return "/";
        }

        return current[..cut];
    }

    // The prefix the walk builds from: "/" for a rooted path, empty for a Windows
    // drive root, whose "C:" segment is walked (and re-queued by a resolved target)
    // like any other segment.
    private static string RootSeed(string path) => path.StartsWith('/', StringComparison.Ordinal) ? "/" : string.Empty;

    // M4 review 10 finding 3: appending to the "/" seed must yield a single
    // slash ("/home"), not a double slash ("//home") - a path with no symlink
    // in it would otherwise never compare equal to an ordinary absolute path.
    private static string AppendSegment(string current, string segment)
    {
        if (current.Length is 0)
        {
            return segment;
        }

        if (current is "/")
        {
            return "/" + segment;
        }

        return current + "/" + segment;
    }

    // A link read has three outcomes, and "not a link" must not be conflated with
    // "the read failed": a failed read (IO error, access denied, unsupported) makes
    // ResolveFinal return null - fail closed - while a plain non-link keeps the
    // segment as written.
    private enum LinkTargetKind
    {
        NotALink,
        Link,
        Failed,
    }

    // One hop of the chain is read here, nothing more: `LinkTarget` is the target
    // exactly as the link names it - the named target for a dangling link too.
    // Not found (a missing segment, an entry that is gone) counts as NotALink;
    // any other failed read is Failed. It must stay a one-hop read:
    // `ResolveLinkTarget(returnFinalTarget: true)` would follow the rest of the
    // chain itself and combine a relative target with the link's directory lexically
    // (`Path.GetFullPath` collapses `..` before the target's directories are
    // resolved); the walk above applies `..` to the resolved prefix instead, the way
    // the kernel does.
    private static LinkTargetKind TryResolveLinkTarget(string path, out string target)
    {
        target = string.Empty;
        try
        {
            // `LinkTarget` hides failures behind null, so probe with an
            // error-reporting lstat first: File.GetAttributes does not follow the
            // link and throws (UnauthorizedAccessException on EACCES).
            FileAttributes attributes = File.GetAttributes(path);
            if (!attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return LinkTargetKind.NotALink;
            }

            FileSystemInfo info = Directory.Exists(path)
                ? new DirectoryInfo(path)
                : new FileInfo(path);
            string? raw = info.LinkTarget;
            if (raw is null)
            {
                return LinkTargetKind.NotALink;
            }

            target = raw;
            return LinkTargetKind.Link;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return LinkTargetKind.NotALink; }

        // ENAMETOOLONG: a component over NAME_MAX cannot exist, so it is missing
        // like ENOENT; a whole path over PATH_MAX of short components can exist
        // and stays unresolvable (fail closed, #815).
        catch (PathTooLongException) when (HasOverlongComponent(path)) { return LinkTargetKind.NotALink; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return LinkTargetKind.Failed; }
    }

    // Every component is checked, not only the last: after an overlong segment
    // stays as spelled, the probes of the segments behind it (`<long>/1.0.0`)
    // throw ENAMETOOLONG while their own last component is short, and they must
    // count as missing too.
    private static bool HasOverlongComponent(string path)
    {
        foreach (string segment in path.Split('/'))
        {
            if (System.Text.Encoding.UTF8.GetByteCount(segment) > MaxNameBytes)
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeRoot(string root)
    {
        string n = NormalizeAbsolute(root);
        if (!n.EndsWith('/', StringComparison.Ordinal))
        {
            n += "/";
        }

        return n;
    }
}
