namespace Sy11a.Gate.Affected;

public sealed class ProjectGraph
{
    private static readonly StringComparer _comparer = StringComparer.Ordinal;

    private readonly HashSet<string> _projects;
    private readonly HashSet<string> _known;
    private readonly Dictionary<string, List<string>> _references;
    private readonly Dictionary<string, List<string>> _dependents;

    public ProjectGraph(IReadOnlyDictionary<string, IReadOnlyList<string>> edges)
    {
        ArgumentNullException.ThrowIfNull(edges);

        _projects = [with(_comparer)];
        _known = [with(_comparer)];
        _references = [with(_comparer)];
        _dependents = [with(_comparer)];

        foreach ((string? project, IReadOnlyList<string>? refs) in edges)
        {
            string normalizedProject = NormalizeFullPath(project);
            _ = _projects.Add(normalizedProject);
            _ = _known.Add(normalizedProject);

            if (!_references.TryGetValue(normalizedProject, out List<string>? refList))
            {
                List<string> created = [];
                refList = created;
                _references[normalizedProject] = refList;
            }

            foreach (string reference in refs)
            {
                string normalizedReference = NormalizeFullPath(reference);
                _ = _known.Add(normalizedReference);
                if (!refList.Contains(normalizedReference))
                {
                    refList.Add(normalizedReference);
                }
            }
        }

        foreach ((string? project, List<string>? references) in _references)
        {
            foreach (string referenced in references)
            {
                if (!_dependents.TryGetValue(referenced, out List<string>? dependents))
                {
                    List<string> created = [];
                    dependents = created;
                    _dependents[referenced] = dependents;
                }

                if (!dependents.Contains(project))
                {
                    dependents.Add(project);
                }
            }
        }

        foreach (List<string> list in _references.Values)
        {
            list.Sort(_comparer);
        }

        foreach (List<string> list in _dependents.Values)
        {
            list.Sort(_comparer);
        }
    }

    public IReadOnlyCollection<string> Projects => _projects;

    // Per M4 review 4 finding 3b: expose direct references so the full-mode
    // expected-project loader can iterate until no new project appears. The
    // references are normalized (full path, forward slashes) and returned in
    // MSBuild evaluation order; an empty list means no ProjectReferences.
    public IReadOnlyList<string> DirectReferences(string projectPath)
    {
        ArgumentNullException.ThrowIfNull(projectPath);
        string normalized = NormalizeFullPath(projectPath);
        if (_references.TryGetValue(normalized, out List<string>? list))
        {
            return list;
        }

        return Array.Empty<string>();
    }

    public bool Contains(string projectPath) =>
        _projects.Contains(NormalizeFullPath(projectPath));

    public bool IsKnown(string projectPath) =>
        _known.Contains(NormalizeFullPath(projectPath));

    public IReadOnlyList<string> DirectDependents(string projectPath)
    {
        ArgumentNullException.ThrowIfNull(projectPath);
        string normalized = NormalizeFullPath(projectPath);
        if (_dependents.TryGetValue(normalized, out List<string>? list))
        {
            return list;
        }
        return Array.Empty<string>();
    }

    public IReadOnlyList<string> TransitiveDependents(string projectPath)
    {
        ArgumentNullException.ThrowIfNull(projectPath);
        string normalized = NormalizeFullPath(projectPath);

        HashSet<string> visited = [with(_comparer)];
        Queue<string> queue = [];

        foreach (string dependent in DirectDependents(normalized))
        {
            if (visited.Add(dependent))
            {
                queue.Enqueue(dependent);
            }
        }

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            foreach (string dependent in DirectDependents(current))
            {
                if (visited.Add(dependent))
                {
                    queue.Enqueue(dependent);
                }
            }
        }

        return visited.ToList();
    }

    // Delegates to PathHelper so graph keys stay in lock-step with the readers
    // that key on NormalizeAbsolute (#841: `\\` folds on Windows only).
    private static string NormalizeFullPath(string path) =>
        PathHelper.NormalizeAbsolute(path);
}
