namespace Sy11a.Docs.Repository;

// The parts of a path of the git index: '/'-separated, relative to the
// root. The helpers below name them, so every rule that needs them reads
// them the same way.
internal static class RepositoryPaths
{
    // The name of the file: the last segment of the path.
    public static string FileName(string path)
    {
        int slash = path.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? path : path[(slash + 1)..];
    }

    // The directory of the path: the segments before the last one, or the
    // root itself for a path at the root.
    public static string DirectoryOf(string path)
    {
        int slash = path.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? string.Empty : path[..slash];
    }

    // The path of a file in a directory: the name at the root, and the
    // name below the directory otherwise.
    public static string PathIn(string directory, string name)
        => directory.Length is 0 ? name : directory + "/" + name;

    // True when a segment of the path is the segment: the path is
    // split on '/', and a segment that equals the segment, compared
    // ordinally, makes it true.
    public static bool HasSegment(string path, string segment)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(segment);

        foreach (string part in path.Split('/'))
        {
            if (string.Equals(part, segment, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The path of an import, resolved against the directory of the file
    // that holds it: the segments of the directory and the segments of
    // the path are joined, and the '.' and the '..' segments are applied.
    // The result is a path relative to the root of the repository.
    //
    // Null when the path leaves the repository: a path at the root of the
    // file system, a path at the home of the machine, a Windows-style path
    // (a UNC path, a path that holds a backslash and a path at a drive of
    // the machine) and a path that climbs above the root with a '..'
    // segment.
    public static string? Resolve(string directory, string path)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(path);

        if (LeavesTheRoot(path))
        {
            return null;
        }

        List<string> segments = [];
        foreach (string segment in directory.Split('/'))
        {
            if (segment.Length > 0)
            {
                segments.Add(segment);
            }
        }

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length is 0 || segment is ".")
            {
                // An empty segment and a segment that names no place: the
                // path goes on.
                continue;
            }

            if (segment is "..")
            {
                if (segments.Count is 0)
                {
                    // The path climbs above the root of the repository.
                    return null;
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(segment);
        }

        return string.Join('/', segments);
    }

    // The full path of an index entry, when it names the index path
    // segment for segment under the root, or null. The comparison is
    // ordinal on every system (a root that differs only in case is not
    // the root: the read falls back to the blob). The separators are
    // passed in, so the comparison is the same on every system for the
    // same strings. Windows drops a trailing dot or space of a segment
    // when it makes a path full, so `a.md.` gives a full path that names
    // `a.md` and is refused. A full path that names the root itself
    // names no file of the index, and is refused.
    internal static string? CheckedFullPath(string full, string fullRoot, string indexPath, char separator, char altSeparator)
    {
        ArgumentNullException.ThrowIfNull(full);
        ArgumentNullException.ThrowIfNull(fullRoot);
        ArgumentNullException.ThrowIfNull(indexPath);

        string rootWithSeparator = fullRoot;
        if (!fullRoot.EndsWith(separator, StringComparison.Ordinal) && !fullRoot.EndsWith(altSeparator, StringComparison.Ordinal))
        {
            rootWithSeparator += separator;
        }

        if (!full.StartsWith(rootWithSeparator, StringComparison.Ordinal))
        {
            return null;
        }

        string relative = full[rootWithSeparator.Length..].Replace(separator, '/');
        if (relative.Length is 0 || !string.Equals(relative, indexPath, StringComparison.Ordinal))
        {
            return null;
        }

        return full;
    }

    // True when the path lies outside the repository before any of its
    // segments is applied.
    private static bool LeavesTheRoot(string path)
    {
        if (path.Length is 0)
        {
            return false;
        }

        if (path[0] is '/' or '~')
        {
            // A path at the root of the file system and a path at the home
            // of the machine both lie outside the repository.
            return true;
        }

        if (path.Contains('\\', StringComparison.Ordinal))
        {
            // A backslash is a separator on Windows, and a path that uses
            // it is read differently there than here (its '..' segments
            // are not applied here), so it is taken to leave the
            // repository: this covers a UNC path, a path rooted at a
            // backslash, and the device paths `\\?\` and `\\.\`.
            return true;
        }

        if (path.Length > 1 && path[1] is ':' && char.IsAsciiLetter(path[0]))
        {
            // A path at a drive of the machine, rooted or relative to the
            // current directory of the drive, lies outside the repository.
            return true;
        }

        return false;
    }
}
