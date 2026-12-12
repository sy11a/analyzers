namespace Sy11a.Test.Mutation;

// The grouping helper for `MutateCommand` (R-091). The
// deepest-containing rule has the same shape as the one
// `TestChangeAnalyzer.DeepestContaining` already applies on the
// changed-lines coverage; this file groups files by their deepest
// owning production project directory and leaves the containment rule
// to that shared helper (R-070, R-091). Both inputs are
// forward-slash, repository-relative, ordinal-compared.
internal static class MutationPaths
{
    // A read-only view, by directory, of the changed `.cs` files whose
    // deepest owning directory in `projectDirectories` is the key. Files
    // not under any directory are dropped. The directories are the
    // repository-relative, forward-slash directories of every production
    // project (the shape `TestChangeAnalyzer.GetProjectDirectory` returns).
    // The result is sorted by directory, then by file path, so the
    // orchestration's per-(test, production) loop is deterministic.
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> GroupChangedFilesByDeepestDirectory(
        IReadOnlyDictionary<string, IReadOnlyList<string>> filesByPath,
        IReadOnlyCollection<string> projectDirectories)
    {
        ArgumentNullException.ThrowIfNull(filesByPath);
        ArgumentNullException.ThrowIfNull(projectDirectories);

        SortedDictionary<string, List<string>> grouped = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, IReadOnlyList<string>> entry in filesByPath)
        {
            string? deepest = TestChangeAnalyzer.DeepestContaining(projectDirectories, entry.Key);
            if (deepest is null)
            {
                continue;
            }

            if (!grouped.TryGetValue(deepest, out List<string>? bucket))
            {
                bucket = [];
                grouped.Add(deepest, bucket);
            }

            bucket.Add(entry.Key);
        }

        Dictionary<string, IReadOnlyList<string>> result = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, List<string>> entry in grouped)
        {
            entry.Value.Sort(StringComparer.Ordinal);
            result.Add(entry.Key, entry.Value);
        }

        return result;
    }
}
