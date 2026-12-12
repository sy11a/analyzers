using Microsoft.CodeAnalysis;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The parent's rebuild of the loaded Solution from a validated load result
// (#1369 S2b, plan section 1.3 "Rebuild"): an AdhocWorkspace of the result's
// projects (RebuiltProjectInfo), every document parsed concurrently, then
// compiled and classified by
// SolutionLoader.BuildLoadedSolutionAsync, with the result's recorded
// evaluation, so the checks get the LoadedSolution the in-process load gave
// them before S2b and no consumer changes.
//
// Fail closed, SY-LOAD naming the project: a document that could not be read
// (RebuildReadFailures), a metadata reference Roslyn cannot read, a replay
// that produced fewer generated documents than the result recorded.
// Invariant (a programming error when broken, never a result's doing): no
// rebuilt project carries an analyzer reference other than the replay, so
// the parent loads no assembly the result names.
internal static class SolutionRebuilder
{
    // The workspace lives until the rebuild is done; the Solution snapshot the
    // LoadedSolution holds stays usable after it is disposed, as the
    // MSBuildWorkspace's did in the in-process load before S2b.
    public static async Task<LoadOutcome> RebuildAsync(ValidatedLoadResult result, string? packagesFolder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        using AdhocWorkspace workspace = new();
        return await PhaseTiming.TimeAsync(LoadPhases.Rebuild, async () => await RebuildCoreAsync(workspace, result, packagesFolder, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private static async Task<LoadOutcome> RebuildCoreAsync(AdhocWorkspace workspace, ValidatedLoadResult result, string? packagesFolder, CancellationToken cancellationToken)
    {
        RebuildReadFailures failures = new();
        try
        {
            Dictionary<int, ProjectId> ids = [];
            foreach (ValidatedProject project in result.Projects)
            {
                ids[project.Id] = ProjectId.CreateNewId(project.Name);
            }

            Solution solution = PhaseTiming.Time(LoadPhases.RebuildSolution, () => AddSolution(workspace, result, ids, failures));
            RequireReplayOnly(solution);
            await PhaseTiming.TimeAsync(
                LoadPhases.RebuildParse,
                async () => await Parallel.ForEachAsync(Documents(solution), cancellationToken, static async (document, token) => _ = await document.GetSyntaxTreeAsync(token).ConfigureAwait(false)).ConfigureAwait(false)).ConfigureAwait(false);
            LoadedSolution loaded = await PhaseTiming.TimeAsync(
                LoadPhases.RebuildCompile,
                async () => await SolutionLoader.BuildLoadedSolutionAsync(solution, packagesFolder, result.Evaluation, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            if (failures.Any)
            {
                throw LoadResultRefusedException.Load($"the rebuild of the loaded solution failed: {failures.First}");
            }

            await PhaseTiming.TimeAsync(LoadPhases.RebuildReplay, async () => await RequireReplayedAsync(solution, result, ids, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            return new LoadOutcome.Ok(loaded, result.Warnings);
        }
        catch (LoadResultRefusedException ex)
        {
            return ex.ToFailed();
        }
    }

    private static Solution AddSolution(AdhocWorkspace workspace, ValidatedLoadResult result, Dictionary<int, ProjectId> ids, RebuildReadFailures failures)
    {
        RebuildMetadataReferences references = new();
        List<ProjectInfo> infos = [.. result.Projects.Select(project => RebuiltProjectInfo.Create(project, ids[project.Id], ids, references, failures))];
        return workspace.AddSolution(SolutionInfo.Create(SolutionId.CreateNewId(), VersionStamp.Default, filePath: null, projects: infos));
    }

    // The documents whose syntax trees are parsed concurrently across the
    // whole solution before the compile: each document keeps its tree, so
    // the compile of each project takes the parsed trees and parses nothing
    // again. Roslyn's own parse, with the project's validated parse options;
    // a read failure is recorded by the document's loader as before.
    private static IEnumerable<Document> Documents(Solution solution)
        => solution.Projects.SelectMany(static project => project.Documents);

    private static void RequireReplayOnly(Solution solution)
    {
        foreach (Project project in solution.Projects)
        {
            if (project.AnalyzerReferences.Count is not 1 || !GeneratorReplayReference.IsReplay(project.AnalyzerReferences[0]))
            {
                throw new InvalidOperationException($"the rebuilt project {project.Name} carries an analyzer reference other than the generator replay (#1369)");
            }
        }
    }

    // Every recorded generated document came back: Roslyn reports a failed
    // AddSource as a generator warning only, so a short replay is caught here.
    private static async Task RequireReplayedAsync(Solution solution, ValidatedLoadResult result, Dictionary<int, ProjectId> ids, CancellationToken cancellationToken)
    {
        foreach (ValidatedProject validated in result.Projects)
        {
            Project project = solution.GetProject(ids[validated.Id]) ?? throw new InvalidOperationException($"the rebuilt solution lost the project {validated.Name} (#1369)");
            int replayed = (await project.GetSourceGeneratedDocumentsAsync(cancellationToken).ConfigureAwait(false)).Count();
            if (replayed != validated.Generated.Count)
            {
                throw LoadResultRefusedException.Load($"project {ShownText.Neutralise(validated.Name)}: the generator replay produced {LoadResultText.Count(replayed)} of the {LoadResultText.Count(validated.Generated.Count)} recorded generated documents");
            }
        }
    }
}
