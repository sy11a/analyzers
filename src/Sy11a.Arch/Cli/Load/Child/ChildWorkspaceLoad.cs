using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli.Load.Child;

// The load child's workspace load (#1369 S2b, plan section 1.1 steps 3-5),
// inside the sandbox: MSBuildWorkspace opens each target - the design-time
// build of every project, repository targets included, in the BuildHost (a
// grandchild in the same PID namespace) - then LoadResultWriter compiles
// each project (its generators run here, and only here, #1377) and records
// the evaluation of the loaded projects and their ProjectReference closure
// through ProjectReferenceReader. WorkspaceFailed diagnostics of kind
// Failure and a non-C# project (#1317) end the load with SY-LOAD; Warnings
// are kept so the parent's report can show them, each naming its project
// (#1355).
//
// Called only after ChildMSBuild registered MSBuildLocator: this class is
// where Microsoft.Build and MSBuildWorkspace types are first touched.
internal static class ChildWorkspaceLoad
{
    public static async Task<ChildLoadOutcome> LoadAllAsync(LoadRequest request, CancellationToken cancellationToken)
    {
        using ProjectReferenceReader evaluation = new();
        List<LoadResult> results = [];
        foreach (LoadRequestTarget target in request.Targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (LoadResult? result, LoadOutcome.Failed? failure) = await LoadOneAsync(target, request.GlobalProperties, evaluation, cancellationToken).ConfigureAwait(false);
            if (failure is not null)
            {
                return new ChildLoadOutcome([], failure);
            }

            results.Add(result!);
        }

        return new ChildLoadOutcome(results, Failure: null);
    }

    // The workspace's creation and its disposal (the BuildHost's shutdown)
    // are each a phase of their own.
    private static async Task<(LoadResult? Result, LoadOutcome.Failed? Failure)> LoadOneAsync(LoadRequestTarget target, IReadOnlyDictionary<string, string>? globalProperties, ProjectReferenceReader evaluation, CancellationToken cancellationToken)
    {
        MSBuildWorkspace msbuild = PhaseTiming.Time(
            LoadPhases.ChildCreate,
            () => globalProperties is null
                ? MSBuildWorkspace.Create()
                : MSBuildWorkspace.Create(globalProperties.ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.Ordinal)));
        try
        {
            return await LoadInAsync(msbuild, target, evaluation, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            PhaseTiming.Time(LoadPhases.ChildClose, () => msbuild.Dispose());
        }
    }

    private static async Task<(LoadResult? Result, LoadOutcome.Failed? Failure)> LoadInAsync(MSBuildWorkspace msbuild, LoadRequestTarget target, ProjectReferenceReader evaluation, CancellationToken cancellationToken)
    {
        ChildWorkspaceDiagnostics diagnostics = ChildWorkspaceDiagnostics.Attach(msbuild);
        Solution solution;
        try
        {
            solution = await PhaseTiming.TimeAsync(LoadPhases.ChildWorkspace, async () => await OpenAsync(msbuild, target.EntryFile, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, new LoadOutcome.Failed($"could not open {target.EntryFile}: {ex.Message}"));
        }

        List<LoadDiagnostic> snapshot = diagnostics.Snapshot(solution);
        if (snapshot.FirstOrDefault(static d => d.Kind is LoadDiagnosticKind.Failure) is { } failure)
        {
            return (null, new LoadOutcome.Failed(failure.Message));
        }

        LoadResult result = await LoadResultWriter.BuildAsync(solution, snapshot, evaluation, target.Nonce, cancellationToken).ConfigureAwait(false);
        return (result, null);
    }

    private static async Task<Solution> OpenAsync(MSBuildWorkspace msbuild, string entryFile, CancellationToken cancellationToken)
    {
        if (IsProjectFile(entryFile))
        {
            Project project = await msbuild.OpenProjectAsync(entryFile, cancellationToken: cancellationToken).ConfigureAwait(false);
            return project.Solution;
        }

        return await msbuild.OpenSolutionAsync(entryFile, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static bool IsProjectFile(string fullPath)
        => Path.GetExtension(fullPath) is { Length: > 0 } extension && extension.EndsWith("proj", StringComparison.OrdinalIgnoreCase);
}
