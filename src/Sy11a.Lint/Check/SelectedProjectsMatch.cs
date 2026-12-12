using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// Pure project-matching part of the selected-projects report: given the
// selected projects and the compiled projects, returns the manifest of
// compiled projects that were selected and one SY-NOTBUILT problem for each
// selected project that did not compile. DirectReferencesOf names the direct
// references of the selected projects (the projects the selected ones
// reference), and LayoutSet widens the manifest with the compiled projects of
// those references, so SY-LAYOUT judges the references of the selection too.
internal static class SelectedProjectsMatch
{
    internal static (List<CompiledProject> Manifest, List<ToolProblem> NotBuilt) Match(IReadOnlyList<SelectedProject> selected, IReadOnlyList<CompiledProject> compiled)
    {
        HashSet<string> selectedPaths = [with(StringComparer.Ordinal)];
        foreach (SelectedProject s in selected)
        {
            _ = selectedPaths.Add(CheckPipeline.NormalizePath(s.FullPath));
        }

        List<CompiledProject> manifest = [];
        HashSet<string> compiledProjectPaths = [with(StringComparer.Ordinal)];
        foreach (CompiledProject project in compiled)
        {
            if (project.ProjectPath is null)
            {
                continue;
            }

            string normalized = CheckPipeline.NormalizePath(project.ProjectPath);
            _ = compiledProjectPaths.Add(normalized);
            if (selectedPaths.Contains(normalized))
            {
                manifest.Add(project);
            }
        }

        List<ToolProblem> notBuilt = [];
        foreach (SelectedProject sp in selected)
        {
            if (!compiledProjectPaths.Contains(CheckPipeline.NormalizePath(sp.FullPath)))
            {
                notBuilt.Add(new ToolProblem("SY-NOTBUILT", $"{sp.Name} was selected but did not compile"));
            }
        }

        return (manifest, notBuilt);
    }

    // The direct references of the selected projects: every project of the
    // dependents map that a selected project depends on directly. The map is
    // keyed by the referenced project and holds that project's direct
    // dependents, so a key is a reference of the selection exactly when one of
    // its dependents is selected. A selected project is no reference of
    // itself - it is in the manifest already. Both sides of the comparison are
    // normalized, and the normalized paths come back deduplicated and
    // ordinal-sorted. A null map (the caller read no graph) means no
    // references at all.
    internal static List<string> DirectReferencesOf(IReadOnlyList<SelectedProject> selected, IReadOnlyDictionary<string, IReadOnlyList<string>>? dependents)
    {
        if (dependents is not { Count: > 0 })
        {
            return [];
        }

        HashSet<string> selectedPaths = [with(StringComparer.Ordinal)];
        foreach (SelectedProject s in selected)
        {
            _ = selectedPaths.Add(CheckPipeline.NormalizePath(s.FullPath));
        }

        HashSet<string> references = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, IReadOnlyList<string>> entry in dependents)
        {
            string normalized = CheckPipeline.NormalizePath(entry.Key);
            if (selectedPaths.Contains(normalized))
            {
                continue;
            }

            foreach (string dependent in entry.Value)
            {
                if (selectedPaths.Contains(CheckPipeline.NormalizePath(dependent)))
                {
                    _ = references.Add(normalized);
                    break;
                }
            }
        }

        List<string> result = [.. references];
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    // The layout set: the manifest of the selected projects plus the compiled
    // projects of their direct references, so SY-LAYOUT judges the references
    // of the selection as well (the build compiles them as dependencies, they
    // are only missing from the manifest). A reference that did not compile is
    // a SY-NOTBUILT problem: the run fails closed, as --full does, instead of
    // judging a project the build never produced. A reference that is no
    // project file has no record to miss and is skipped silently.
    internal static (List<CompiledProject> LayoutProjects, List<ToolProblem> ReferencesNotBuilt) LayoutSet(List<CompiledProject> manifest, List<string> references, IReadOnlyList<CompiledProject> compiled)
    {
        List<CompiledProject> layoutProjects = [.. manifest];
        List<ToolProblem> referencesNotBuilt = [];
        foreach (string reference in references)
        {
            CompiledProject? match = null;
            string normalizedReference = CheckPipeline.NormalizePath(reference);
            foreach (CompiledProject project in compiled)
            {
                if (project.ProjectPath is { } projectPath
                    && string.Equals(CheckPipeline.NormalizePath(projectPath), normalizedReference, StringComparison.Ordinal))
                {
                    match = project;
                    break;
                }
            }

            if (match is not null)
            {
                layoutProjects.Add(match);
                continue;
            }

            if (reference.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                referencesNotBuilt.Add(new ToolProblem("SY-NOTBUILT",
                    $"{Path.GetFileNameWithoutExtension(reference)} is a direct reference of a selected project but did not compile"));
            }
        }

        return (layoutProjects, referencesNotBuilt);
    }
}
