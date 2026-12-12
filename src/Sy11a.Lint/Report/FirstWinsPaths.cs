namespace Sy11a.Lint.Report;

// The one ordinal first-wins dedup the sandbox bind lists share (#486, #1043):
// the NuGet config chain (NuGetConfigBinds), the walked-up build files
// (AncestorBuildFiles) and the merge of the two (BuildSandboxPlan) all keep
// the first occurrence of a path, compared ordinally, and drop the later ones.
internal static class FirstWinsPaths
{
    // Adds the path to `into` when `seen` has not met it yet. True when the
    // path was added.
    public static bool Add(string path, HashSet<string> seen, List<string> into)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(into);

        if (!seen.Add(path))
        {
            return false;
        }

        into.Add(path);
        return true;
    }

    public static void AddAll(IEnumerable<string> paths, HashSet<string> seen, List<string> into)
    {
        ArgumentNullException.ThrowIfNull(paths);

        foreach (string path in paths)
        {
            _ = Add(path, seen, into);
        }
    }
}
