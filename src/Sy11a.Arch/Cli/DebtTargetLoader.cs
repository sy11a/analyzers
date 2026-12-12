namespace Sy11a.Arch.Cli;

// Loads every target's solution or project in ONE load child (#1369 S2b:
// one MSBuild for the whole load, #1383), deduplicating C# projects by
// assembly name. Each project carries the `LoadedSolution` it was loaded
// from so the re-evaluator can look up analyzer-config options for the same
// symbol. A load failure aborts; per R-003 there is no partial result.
internal static class DebtTargetLoader
{
    public static async Task<DebtLoadResult?> LoadAllAsync(
        IReadOnlyList<string> targets,
        string workingDirectory,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        LoadBatchOutcome batch = await SolutionLoader.LoadAllAsync(targets, workingDirectory, repositoryRoot, globalProperties: null, pinnedWorkspaceFiles: [], workspace: null, cancellationToken).ConfigureAwait(false);
        if (batch.Failure is { } failure)
        {
            await Console.Error.WriteLineAsync($"sy11a-arch: {failure.RuleId}: {failure.Reason}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        Dictionary<string, LoadedProject> projectsByAssembly = [with(StringComparer.Ordinal)];
        Dictionary<string, LoadedSolution> solutionsByProject = [with(StringComparer.Ordinal)];
        foreach (LoadOutcome.Ok ok in batch.Loaded)
        {
            foreach (LoadedProject project in ok.Solution.Projects)
            {
                projectsByAssembly[project.AssemblyName] = project;
                solutionsByProject[project.AssemblyName] = ok.Solution;
            }
        }

        return new DebtLoadResult(projectsByAssembly, solutionsByProject);
    }
}
