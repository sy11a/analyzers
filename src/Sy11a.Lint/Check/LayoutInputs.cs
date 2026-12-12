using Sy11a.Gate.Affected;

namespace Sy11a.Lint.Check;

// The SY-LAYOUT inputs derived from the graph read the check already made:
// the root the tests/-versus-production split is measured from, and the direct
// dependents of every referenced project. Both are computed here, beside each
// other, so the caller reads them from one place and CheckPipeline keeps to the
// pipeline itself. Nothing here reads the file system beyond the paths the
// caller hands in.
internal static class LayoutInputs
{
    // The root the tests/-versus-production split is measured from. A solution
    // target (also a solution filter) lives in the repository root of a run, so
    // its directory is that root; any other graph target is a single project,
    // whose repository root is the layout root. Normalized like every other
    // path the pipeline hands on.
    internal static string RootOf(string graphTarget, string repositoryRoot)
    {
        if (!graphTarget.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            && !graphTarget.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
            && !graphTarget.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase))
        {
            return CheckPipeline.NormalizePath(repositoryRoot);
        }

        string? directory = Path.GetDirectoryName(graphTarget);
        return CheckPipeline.NormalizePath(string.IsNullOrEmpty(directory) ? repositoryRoot : directory);
    }

    // Merge the project graphs read while walking the reference closure. The
    // union keeps every project's direct references, so a project referenced
    // only from an out-of-solution project still has its dependent in the
    // SY-LAYOUT map. References are deduplicated and ordinal-sorted; projects
    // without references remain keys with an empty list.
    internal static ProjectGraph Merge(ProjectGraph first, List<ProjectGraph> rest)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(rest);

        Dictionary<string, IReadOnlyList<string>> edges = [with(StringComparer.Ordinal)];
        AddGraph(first);
        foreach (ProjectGraph graph in rest)
        {
            AddGraph(graph);
        }

        return new ProjectGraph(edges);

        void AddGraph(ProjectGraph graph)
        {
            foreach (string project in graph.Projects)
            {
                HashSet<string> references = [with(StringComparer.Ordinal)];
                if (edges.TryGetValue(project, out IReadOnlyList<string>? existing))
                {
                    foreach (string reference in existing)
                    {
                        _ = references.Add(reference);
                    }
                }

                foreach (string reference in graph.DirectReferences(project))
                {
                    _ = references.Add(reference);
                }

                List<string> sorted = [.. references];
                sorted.Sort(StringComparer.Ordinal);
                edges[project] = sorted;
            }
        }
    }

    // The direct dependents of every project in the graph, keyed by the
    // referenced project - the one exception the layout rule allows (a library
    // under tests/ referenced by test projects alone) is decided from it.
    // ProjectGraph already holds the dependents of every referenced project
    // (sorted, deduplicated, ordinal), so the map is a projection of that: the
    // keys are the referenced projects of the graph, and each value is the
    // list the graph itself hands out. A project nothing references is absent
    // rather than mapped to an empty list, so the layout rule reads the map's
    // keys as the projects that have dependents at all.
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> DependentsOf(ProjectGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);

        Dictionary<string, IReadOnlyList<string>> dependents = [with(StringComparer.Ordinal)];
        foreach (string project in graph.Projects)
        {
            foreach (string referenced in graph.DirectReferences(project))
            {
                IReadOnlyList<string> direct = graph.DirectDependents(referenced);
                if (direct.Count > 0)
                {
                    dependents[referenced] = direct;
                }
            }
        }

        return dependents;
    }
}
