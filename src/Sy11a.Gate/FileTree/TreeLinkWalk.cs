namespace Sy11a.Gate.FileTree;

// The one link walk of every gate (#794): it grew out of Deps' walk of the
// report path, and it holds the tree boundary the way Docs compares paths
// (#807: the case counts only where the file system ignores it, and the
// prefix of the device namespace counts for nothing).
//
// The walk over the segments of a report path below the root of the
// repository (review 1.1-r1, MINOR 1): the checkout is a foreign tree, and
// a commit can plant a link at a directory on the way to the report or at
// the report file itself. Nothing of the run may travel through such a
// link, so the way is checked before anything is created on it.
//
// The boundary of the walk is the canonical root — the repository root
// with every link on it resolved — so a path that reaches the tree through
// an alias of the root (`/alias/artifacts/x.sarif` with `/alias` a link to
// the root, or `/home` a link to `/var/home`) is walked too: what is below
// the root is named the same way, whatever name brought the walk there.
// The part of the path above the canonical root, and a path that never
// comes under it, is the caller's choice: it is not checked, and the
// write follows it as named. A link up there is followed one level at a
// time and the walk goes on from its target, so a link that leads into
// the tree does not carry the walk past the tree's own links.
public static class TreeLinkWalk
{
    // The separators of a path: the one of the git index ('/'), the one
    // of the system and the one the system takes as an alternative.
    private static readonly char[] _separators =
        ['/', Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    // How many links one walk may follow, the kernel's own limit: past
    // this the way is a loop (a link that leads back onto the way). The
    // walk over a report path fails closed instead of chasing it; the
    // walk over the canonical root, which cannot fail the run, keeps the
    // root as spelled.
    private const int MaxLinksFollowed = 40;

    // The first segment on the way to the report file that the run cannot
    // take, or null when the way is clear. The file itself is a segment:
    // a link at the target is found here, not written through.
    //
    // The way is walked the way realpath walks, one pending segment at a
    // time, the place the walked prefix names kept resolved. While that
    // place is not at or below the canonical root, a segment that names a
    // link is followed one level only and the target's segments are
    // walked in its place — above the boundary the caller's file system
    // is the caller's choice, and a link that leads into the tree must
    // not carry the walk past the tree's own links. From the first
    // segment whose resolved place is at or below the canonical root on,
    // every further segment goes through the `KindOf` test, and an
    // obstruction is named as the walk reached it.
    //
    // An obstruction is handed back under two names: the place the walk
    // reached it (`Path`) and the caller's spelling of the way there
    // (`Spelled`). The spelling is kept apart from the walk and grows
    // only with the segments the caller spelled: while the walk runs
    // through the target of a link above the root it stays at the
    // segment that named the link, for the caller spelled nothing inside
    // the target. The two names differ exactly where the way to the
    // obstruction went through such a link.
    //
    // `Unreadable` marks a segment whose link state the file system would
    // not tell, and a walk that ran past the limit of links followed (a
    // loop): the walk fails closed, and the caller refuses the path.
    public static TreeObstruction? FirstObstruction(string outputPath, string repositoryRoot)
    {
        string canonicalRoot = CanonicalRoot(repositoryRoot);
        string full = Path.GetFullPath(outputPath);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        Stack<(string Segment, bool Callers)> pending = new();
        PushSegments(pending, full, callers: true);
        string resolved = root;

        // The caller's spelling of the walked prefix, grown by the
        // caller's own segments alone.
        string spelled = root;
        int links = 0;
        while (pending.TryPop(out (string Segment, bool Callers) item))
        {
            (string segment, bool callers) = item;
            if (callers)
            {
                // The caller's way grows by this segment as the caller
                // spelled it; the segments of a followed target name
                // places the caller never spelled, and add nothing.
                spelled = Path.Combine(spelled, segment);
            }

            if (segment is ".")
            {
                continue;
            }

            if (segment is "..")
            {
                resolved = ParentOf(resolved);
                continue;
            }

            string named = Path.Combine(resolved, segment);
            if (PathBoundary.IsAtOrUnder(resolved, canonicalRoot))
            {
                SegmentKind kind = KindOf(named);
                if (kind is not SegmentKind.Plain)
                {
                    return new TreeObstruction(named, spelled, kind is SegmentKind.Unreadable);
                }
            }
            else if (TargetOf(named) is { } target)
            {
                if (++links > MaxLinksFollowed)
                {
                    return new TreeObstruction(named, spelled, Unreadable: true);
                }

                resolved = QueuedTarget(pending, resolved, target);
                continue;
            }

            resolved = named;
        }

        return null;
    }

    // The full path of the first link on the way from the canonical
    // repository root down to a tracked relative path below it, or null
    // when there is none. The answer never fails the caller: a non-null
    // one makes the caller read the blob the index names instead of the
    // working tree (#781), and the one answer the walk must not give is
    // a null over a way that holds a link.
    //
    // The path is relative to the root and lies below it. The walk goes
    // segment by segment, from the root down to the file itself, because
    // every segment can be the link: a link in a parent directory is on
    // the way to every file under it, and a read follows it. The relative
    // path is split on every separator it can carry, the '/' of the git
    // index as much as the separator of the system, and the walk starts
    // from the root as the callers hold it, the canonical one.
    //
    // Every segment is tested with the walk's own `KindOf`: a link, a
    // reparse point, or a segment whose link state the file system would
    // not tell is the finding, and the segment's path is handed back.
    //
    // The walk stops at the first segment that is not there: what lies
    // behind a segment that does not exist is not on the way to the path,
    // and nothing further can be a link.
    //
    // A segment that is '.' or '..' names no place, and the walk ends
    // with the path walked so far as the finding: the walk and the open
    // must see the same path, and a path that names no place is one the
    // gate must not open. Git refuses such a path in the index
    // (verify_path), so it belongs to no real repository, and the walk
    // fails closed: the caller reads the blob the index names instead of
    // the working tree.
    public static string? FirstLink(string root, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(relativePath);

        string current = Path.GetFullPath(root);
        foreach (string segment in relativePath.Split(_separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..")
            {
                // The segment names no place: the walk stops here and hands
                // the path walked so far back, so that the caller does not
                // read the working tree.
                return current;
            }

            current = Path.Combine(current, segment);
            if (KindOf(current) is not SegmentKind.Plain)
            {
                return current;
            }

            if (!IsThere(current))
            {
                return null;
            }
        }

        return null;
    }

    // The place one directory up. The root of a path is its own parent: a
    // `..` there does not take the walk out of the file system.
    private static string ParentOf(string resolved)
    {
        string? parent = Path.GetDirectoryName(resolved);
        return string.IsNullOrEmpty(parent) ? resolved : parent;
    }

    // A link above the boundary, followed one level only: the segments of
    // the target are queued in front of the rest of the way, an absolute
    // target restarts the walk at its path root, a relative one at the
    // directory of the link. A dangling link is followed the same way,
    // what it names lies outside the tree either way. Returns the place
    // the target is walked from. The segments queued are the link's, not
    // the caller's: they grow the walk's resolved place alone, and the
    // caller's spelling stays at the segment that named the link.
    //
    // The rule of the root a rooted target restarts at is the rule of
    // the link target: a target that is fully qualified is taken as it
    // is, and a target that is rooted but not fully qualified ('\foo',
    // 'C:foo') begins at a root: the root of the link counts and not
    // the current drive of the process, so a link on D: that names
    // '\foo' points at 'D:\foo'. A target that is not rooted is taken
    // from the directory that holds the link. On Unix every rooted
    // target is fully qualified, so the rule changes nothing there.
    private static string QueuedTarget(Stack<(string Segment, bool Callers)> pending, string resolved, string target)
    {
        // Rooted, not absolute: the root is asked for (Path.GetPathRoot), not for a fully qualified path (#1118).
        if (!string.IsNullOrEmpty(Path.GetPathRoot(target)))
        {
            if (Path.IsPathFullyQualified(target))
            {
                resolved = Path.GetPathRoot(target) ?? resolved;
            }
            else
            {
                string? linkRoot = Path.GetPathRoot(resolved);
                resolved = linkRoot ?? Path.GetPathRoot(target) ?? resolved;
            }
        }

        // The segments queued are the target's name under the root it
        // begins at: the separators of a root ('\foo') and the drive of
        // a root ('C:foo') are dropped, so that the name is walked
        // under the place chosen above.
        PushSegments(pending, target, callers: false);
        return resolved;
    }

    // The segments of a path, queued so the first one is walked next. The
    // root of an absolute path is not a segment; `.` and `..` are queued
    // as they come, the walk takes them the way it takes every segment.
    // Each segment carries whether the caller spelled it: the caller's
    // own segments are the ones the walk's spelling grows by, the
    // segments of a followed target are not.
    private static void PushSegments(Stack<(string Segment, bool Callers)> pending, string path, bool callers)
    {
        string root = Path.GetPathRoot(path) ?? string.Empty;
        string[] segments = path[root.Length..].Split(_separators, StringSplitOptions.RemoveEmptyEntries);
        for (int i = segments.Length - 1; i >= 0; i--)
        {
            pending.Push((segments[i], callers));
        }
    }

    // The target a link names, read one level only: `LinkTarget` of a
    // dangling link is its target, a missing target included. An entry
    // whose link state the file system would not tell is taken as a plain
    // one — above the boundary that is the caller's choice.
    private static string? TargetOf(string candidate)
    {
        try
        {
            return new FileInfo(candidate).LinkTarget ?? new DirectoryInfo(candidate).LinkTarget;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The repository root with every link on it resolved and the ending
    // separator trimmed: the boundary every output path is held against.
    // The root is the caller's, so every link on it is resolved to the
    // final target.
    private static string CanonicalRoot(string repositoryRoot)
    {
        int links = 0;
        return Path.TrimEndingDirectorySeparator(Resolved(repositoryRoot, ref links));
    }

    // The place the path names once every link on it is resolved, the
    // equivalent of realpath, used for the canonical root alone: each
    // segment is appended to the place of the prefix, and a segment that
    // names a link is replaced by the resolved walk over its final
    // target, so a link in the middle of that target goes too. A segment
    // whose link state the file system would not tell is taken as named.
    //
    // The links followed are counted, and the count is shared by the
    // whole walk and bounded at MaxLinksFollowed: a cycle of links must
    // not make the walk loop or overflow the stack. When the bound is
    // hit the rest of the way is taken as spelled, as when the file
    // system would not tell: the root is the caller's, and the run is
    // not failed over it.
    private static string Resolved(string path, ref int links)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        string resolved = root;
        foreach (string segment in full[root.Length..].Split(_separators, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Followed(resolved, segment, ref links);
        }

        return resolved;
    }

    // One segment of the way to the canonical root: a plain segment is
    // taken as named, and a segment that names a link is resolved to its
    // final target and continued from there — a dangling link is followed
    // as named, the root is the caller's. A link past the bound is not
    // followed: the segment is taken as named and the walk goes on, so a
    // cycle ends the walk and not the run.
    private static string Followed(string resolved, string segment, ref int links)
    {
        string candidate = Path.Combine(resolved, segment);
        try
        {
            string? target = Directory.ResolveLinkTarget(candidate, returnFinalTarget: true)?.FullName;
            if (target is null)
            {
                return candidate;
            }

            if (++links > MaxLinksFollowed)
            {
                return candidate;
            }

            return Resolved(target, ref links);
        }
        catch (IOException)
        {
            return candidate;
        }
        catch (UnauthorizedAccessException)
        {
            return candidate;
        }
    }

    // What one segment of the way is. The order is the fix of the minus-one
    // bug (review 1.1-r1, MINOR 2): the attributes of an entry that is not
    // there read as every flag set, so a not-yet-written report file looked
    // like a link. The link is asked about itself first — `LinkTarget` of a
    // dangling link is its target, a missing target included — and the
    // attributes come last, only for an entry that is there. An entry that
    // cannot be read at all is never `Plain`.
    private static SegmentKind KindOf(string segment)
    {
        try
        {
            return NamesALink(segment) || (IsThere(segment) && CarriesAReparsePoint(segment))
                ? SegmentKind.Link
                : SegmentKind.Plain;
        }
        catch (IOException)
        {
            return SegmentKind.Unreadable;
        }
        catch (UnauthorizedAccessException)
        {
            return SegmentKind.Unreadable;
        }
    }

    // True when the entry names the place it points at: a symlink, also a
    // dangling one, also one to a directory.
    private static bool NamesALink(string segment)
    {
        return new FileInfo(segment).LinkTarget is not null
            || new DirectoryInfo(segment).LinkTarget is not null;
    }

    // True when the entry is there: a file or a directory. The target of a
    // dangling link is not there, but the link itself was found before.
    private static bool IsThere(string segment)
        => File.Exists(segment) || Directory.Exists(segment);

    // True when the entry is a reparse point without a target of its own (a
    // mount point, a junction that names nothing): the write must not take
    // such a directory for a plain one.
    private static bool CarriesAReparsePoint(string segment)
    {
        return new FileInfo(segment).Attributes.HasFlag(FileAttributes.ReparsePoint)
            || new DirectoryInfo(segment).Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    private enum SegmentKind
    {
        Plain,
        Link,
        Unreadable,
    }
}
