using Sy11a.Gate;

namespace Sy11a.Test;

// The transitive ProjectReference closure of every small-tier test project (R-082,
// operator decision 2026-10-12). R-082 applies only in projects a small test
// project reaches — directly or through a referencing library — so the closure is
// transitive. Paths are PathHelper.NormalizeAbsolute paths (absolute,
// OS-native; `\\` folded only on Windows), compared ordinally; the graph's
// DirectReferences and the small-test paths it expands from are both
// normalised the same way. Each visited project is expanded once, so a
// small test project that transitively references the same production
// project twice still contributes it once.
internal static class SmallTestedProjects
{
    public static IReadOnlySet<string> Compute(
        IEnumerable<string> smallTestProjectPaths,
        Func<string, IReadOnlyList<string>> directReferences)
    {
        ArgumentNullException.ThrowIfNull(smallTestProjectPaths);
        ArgumentNullException.ThrowIfNull(directReferences);

        HashSet<string> visited = [with(StringComparer.Ordinal)];
        Queue<string> queue = [];
        foreach (string path in smallTestProjectPaths)
        {
            string normalized = PathHelper.NormalizeAbsolute(path);
            if (visited.Add(normalized))
            {
                queue.Enqueue(normalized);
            }
        }

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            foreach (string reference in directReferences(current))
            {
                string normalized = PathHelper.NormalizeAbsolute(reference);
                if (visited.Add(normalized))
                {
                    queue.Enqueue(normalized);
                }
            }
        }

        return visited;
    }
}