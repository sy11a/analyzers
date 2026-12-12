namespace Sy11a.Gate;

// The repository-relative path as the repository holds it: the
// segments of a `/`-separated path resolved — the empty ones and the
// `.` ones dropped, the `..` ones popping one segment each — and the
// path joined again with `/`. Null when the path leaves the root of
// the repository: a `..` that pops past it. The gates that resolve a
// path — the tree listing of a head, the projects a solution lists —
// resolve it here, the one way.
public static class RepositoryPath
{
    // The resolved path, or null when the path leaves the root. The
    // path is taken as it is written: the separators are the caller's
    // own (`/`), for a path the repository holds is `/`-separated.
    public static string? Resolve(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        List<string> segments = [];
        foreach (string segment in path.Split('/'))
        {
            if (segment.Length is 0 || segment is ".")
            {
                continue;
            }

            if (segment is "..")
            {
                if (segments.Count is 0)
                {
                    return null;
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(segment);
        }

        return string.Join('/', segments);
    }
}
