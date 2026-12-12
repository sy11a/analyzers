using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// The compilations of every project of a Solution, created concurrently
// before a caller walks the projects in order (#1369 S2b, plan section 4's
// first performance fallback; #1368: consumer gate speed is first-class).
// Roslyn shares one compilation per project across callers and builds a
// dependency's compilation once for every project referencing it, so the
// ordered walk after this finds each one done. The load child warms its
// MSBuildWorkspace solution (the source generators run here), the parent
// its rebuilt one (the generator replay; SolutionRebuilder parsed every
// document before).
// The child leaves out the projects GeneratorFreeProjects names.
internal static class SolutionCompilations
{
    // The projects in the solution's order, each compiled but the uncompiled ones.
    public static async Task<List<Project>> CompiledProjectsAsync(Solution solution, HashSet<ProjectId> uncompiled, CancellationToken cancellationToken)
    {
        List<Project> projects = [.. solution.Projects];
        await Parallel.ForEachAsync(projects.Where(project => !uncompiled.Contains(project.Id)), cancellationToken, async (project, token) => _ = await project.GetCompilationAsync(token).ConfigureAwait(false)).ConfigureAwait(false);
        return projects;
    }
}
