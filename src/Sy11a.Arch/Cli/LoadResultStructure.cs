using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The structure of a load result's projects (#1369 S2b, plan section 1.3).
internal static class LoadResultStructure
{
    // Unique ids; project references only to ids in the result; no cycle
    // (Roslyn throws on one, so the parent checks first and names it).
    public static void Check(IReadOnlyList<ValidatedProject> projects)
    {
        Dictionary<int, ValidatedProject> byId = [];
        foreach (ValidatedProject project in projects)
        {
            if (!byId.TryAdd(project.Id, project))
            {
                throw LoadResultRefusedException.Sandbox($"the project id {LoadResultText.Count(project.Id)} is used twice");
            }
        }

        foreach (ValidatedProject project in projects)
        {
            foreach (ValidatedProjectReference reference in project.ProjectReferences)
            {
                if (!byId.ContainsKey(reference.ProjectId))
                {
                    throw LoadResultRefusedException.Sandbox($"project {ShownText.Neutralise(project.Name)} references the project id {LoadResultText.Count(reference.ProjectId)}, which the result does not hold");
                }
            }
        }

        RequireAcyclic(projects, byId);
    }

    // Completeness: every project the parent itself finds in the solution
    // file (SolutionProjectFiles) is in the result, by its normalized path.
    // A result may hold more (a project file target loads its references).
    // A missing project is SY-LOAD: the run would judge less than it was
    // told to load.
    public static void RequireComplete(IReadOnlyList<ValidatedProject> projects, IReadOnlyCollection<string> expectedProjectFiles)
    {
        HashSet<string> loaded = new(projects.Select(project => ProcessHelpers.NormalizeFullPath(project.ProjectFile)), StringComparer.Ordinal);
        foreach (string expected in expectedProjectFiles)
        {
            if (!loaded.Contains(ProcessHelpers.NormalizeFullPath(expected)))
            {
                throw LoadResultRefusedException.Load($"the solution lists the project {ShownText.Neutralise(expected)}, which the workspace load result does not hold");
            }
        }
    }

    // An iterative depth-first walk with three colours: a reference to a
    // project still on the walk's path closes a cycle.
    private static void RequireAcyclic(IReadOnlyList<ValidatedProject> projects, Dictionary<int, ValidatedProject> byId)
    {
        Dictionary<int, bool> done = [];
        foreach (ValidatedProject start in projects)
        {
            if (done.ContainsKey(start.Id))
            {
                continue;
            }

            Stack<(ValidatedProject Project, int Next)> path = new([(start, 0)]);
            done[start.Id] = false;
            while (path.TryPop(out (ValidatedProject Project, int Next) top))
            {
                if (top.Next >= top.Project.ProjectReferences.Count)
                {
                    done[top.Project.Id] = true;
                    continue;
                }

                path.Push((top.Project, top.Next + 1));
                ValidatedProject target = byId[top.Project.ProjectReferences[top.Next].ProjectId];
                if (done.TryGetValue(target.Id, out bool finished))
                {
                    if (!finished)
                    {
                        throw LoadResultRefusedException.Sandbox($"the project references form a cycle through {ShownText.Neutralise(top.Project.Name)} and {ShownText.Neutralise(target.Name)}");
                    }

                    continue;
                }

                done[target.Id] = false;
                path.Push((target, 0));
            }
        }
    }
}
