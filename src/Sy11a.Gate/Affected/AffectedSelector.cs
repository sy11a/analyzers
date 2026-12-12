namespace Sy11a.Gate.Affected;

public static class AffectedSelector
{
    private static readonly HashSet<string> _fullReasonFilenames =
        [
            with(StringComparer.OrdinalIgnoreCase),
            "Directory.Build.props",
            "Directory.Build.targets",
            "Directory.Packages.props",
            "global.json",
            ".editorconfig",
            "NuGet.config",
        ];

    private static readonly HashSet<string> _fullReasonExtensions =
        [
            with(StringComparer.OrdinalIgnoreCase),
            ".globalconfig",
            ".sln",
            ".slnx",
        ];

    public static AffectedSelection Select(
        string repositoryRoot,
        IReadOnlyList<string> changedFiles,
        ProjectGraph graph)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(changedFiles);
        ArgumentNullException.ThrowIfNull(graph);

        string normalizedRoot = NormalizeFullPath(repositoryRoot);
        (HashSet<string> changedProjects, string? fullReason) = BuildChangedProjectsAndFullReason(changedFiles, normalizedRoot, graph);

        if (fullReason is not null)
        {
            return new AffectedSelection(
                AffectedKind.Full,
                Array.Empty<SelectedProject>(),
                fullReason);
        }

        Dictionary<string, (SelectionReason Reason, string? Via)> visited = BuildDependencyClosure(changedProjects, graph);
        List<SelectedProject> selected = ToSelectedProjects(visited, graph);

        if (selected.Count is 0)
        {
            return new AffectedSelection(
                AffectedKind.Nothing,
                Array.Empty<SelectedProject>(),
                FullReason: null);
        }

        return new AffectedSelection(AffectedKind.Projects, selected, FullReason: null);
    }

    private static (HashSet<string> changedProjects, string? fullReason) BuildChangedProjectsAndFullReason(
        IReadOnlyList<string> changedFiles, string normalizedRoot, ProjectGraph graph)
    {
        HashSet<string> changedProjects = [with(StringComparer.Ordinal)];
        string? fullReason = null;

        foreach (string? file in changedFiles.Order(StringComparer.Ordinal))
        {
            string? projectDir = FindProjectDirectory(file, normalizedRoot);
            if (projectDir is null)
            {
                if (fullReason is null && IsFullReasonFile(file))
                {
                    fullReason = file;
                }
                continue;
            }

            foreach (string csproj in EnumerateCsproj(projectDir))
            {
                string fullPath = NormalizeFullPath(csproj);
                if (graph.IsKnown(fullPath))
                {
                    _ = changedProjects.Add(fullPath);
                }
            }
        }

        return (changedProjects, fullReason);
    }

    private static Dictionary<string, (SelectionReason Reason, string? Via)> BuildDependencyClosure(
        HashSet<string> changedProjects, ProjectGraph graph)
    {
        Dictionary<string, (SelectionReason Reason, string? Via)> visited =
            [with(StringComparer.Ordinal)];
        Queue<string> queue = [];

        foreach (string? project in changedProjects.Order(StringComparer.Ordinal))
        {
            visited[project] = (SelectionReason.Changed, null);
            queue.Enqueue(project);
        }

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            string currentName = Path.GetFileNameWithoutExtension(current);
            foreach (string dependent in graph.DirectDependents(current))
            {
                if (visited.ContainsKey(dependent))
                {
                    continue;
                }

                visited[dependent] = (SelectionReason.Dependent, currentName);
                queue.Enqueue(dependent);
            }
        }

        return visited;
    }

    private static List<SelectedProject> ToSelectedProjects(
        Dictionary<string, (SelectionReason Reason, string? Via)> visited, ProjectGraph graph)
    {
        return [.. visited
            .Where(kv => graph.Contains(kv.Key))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new SelectedProject(
                Path.GetFileNameWithoutExtension(kv.Key),
                kv.Key,
                kv.Value.Reason,
                kv.Value.Via)),];
    }

    private static string? FindProjectDirectory(string repoRelativeFile, string normalizedRoot)
    {
        string absolute = Path.GetFullPath(Path.Combine(normalizedRoot, repoRelativeFile));
        string? startDir = Path.GetDirectoryName(absolute);
        if (string.IsNullOrEmpty(startDir))
        {
            return null;
        }

        string? currentDir = startDir;
        while (currentDir is not null)
        {
            string normalizedCurrent = NormalizeFullPath(currentDir);

            if (!IsUnderOrEqual(normalizedCurrent, normalizedRoot))
            {
                return null;
            }

            if (Directory.Exists(currentDir) && HasCsproj(currentDir))
            {
                return currentDir;
            }

            if (string.Equals(normalizedCurrent, normalizedRoot, StringComparison.Ordinal))
            {
                return null;
            }

            string? parent = Path.GetDirectoryName(currentDir);
            if (parent == currentDir)
            {
                return null;
            }

            currentDir = parent;
        }

        return null;
    }

    private static bool HasCsproj(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.csproj").Any();
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (ArgumentException) { return false; }
        catch (System.Security.SecurityException) { return false; }
    }

    private static IEnumerable<string> EnumerateCsproj(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.csproj");
        }
        catch (IOException) { return Array.Empty<string>(); }
        catch (UnauthorizedAccessException) { return Array.Empty<string>(); }
        catch (ArgumentException) { return Array.Empty<string>(); }
        catch (System.Security.SecurityException) { return Array.Empty<string>(); }
    }

    // Whether a changed file, by its name alone, can widen a selection: a
    // full-build reason (IsFullReasonFile, the same list Select uses) or a
    // source or project file (`*.cs`, `*.*proj`, `*.props`, `*.targets`).
    // GitChanges keeps such a file in the change set even when it is an
    // untracked file under the tool's own artifacts root (#1372, fail
    // closed).
    internal static bool IsBuildInputFile(string repoRelativeFile)
    {
        ArgumentNullException.ThrowIfNull(repoRelativeFile);
        if (IsFullReasonFile(repoRelativeFile))
        {
            return true;
        }

        string ext = Path.GetExtension(repoRelativeFile);
        return ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".props", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".targets", StringComparison.OrdinalIgnoreCase)
            || (ext.Length > "proj".Length + 1 && ext.EndsWith("proj", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsFullReasonFile(string repoRelativeFile)
    {
        string name = Path.GetFileName(repoRelativeFile);
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        string ext = Path.GetExtension(name);
        return _fullReasonFilenames.Contains(name)
            || (ext.Length > 0 && _fullReasonExtensions.Contains(ext));
    }

    private static bool IsUnderOrEqual(string current, string root)
    {
        if (string.Equals(current, root, StringComparison.Ordinal))
        {
            return true;
        }

        return current.StartsWith(root + "/", StringComparison.Ordinal);
    }

    private static string NormalizeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path).Replace('\\', '/');
        }
        catch (ArgumentException) { return path.Replace('\\', '/'); }
        catch (PathTooLongException) { return path.Replace('\\', '/'); }
        catch (NotSupportedException) { return path.Replace('\\', '/'); }
        catch (System.Security.SecurityException) { return path.Replace('\\', '/'); }
    }
}
