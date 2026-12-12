using System.Text.Json;
using Microsoft.CodeAnalysis;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The load child's writer of the load result (#1369 S2b): a loaded
// MSBuildWorkspace Solution, its load warnings and the recorded evaluation
// become one schema v1 LoadResult (LoadResultProjectWriter per project, in
// the solution's order), or the Failed result of a load that failed. The
// file is written with the same source-generated contract the parent reads
// with; the parent trusts none of it (LoadResultReader). The load child
// (Load.Child.ChildWorkspaceLoad) is its one caller.
internal static class LoadResultWriter
{
    // The compile of every project is the generators phase: each project's
    // compilation runs its generators there; a project GeneratorFreeProjects
    // names is not compiled. The evaluation of every project and of the
    // ProjectReference closure beyond them (the evaluation phase) runs on its
    // own task meanwhile: MSBuild evaluation does not wait on the compile,
    // and nothing else uses the recorder or the path interner until both are
    // done. Then each project is written (the record phase).
    public static async Task<LoadResult> BuildAsync(Solution solution, IReadOnlyList<LoadDiagnostic> warnings, IProjectEvaluation evaluation, string nonce, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(solution);
        ArgumentNullException.ThrowIfNull(warnings);
        ArgumentNullException.ThrowIfNull(evaluation);
        LoadResultPathInterner paths = new();
        LoadResultEvaluationRecorder recorder = new(evaluation, paths);
        List<string> projectFiles = [.. solution.Projects.Select(static project => project.FilePath).OfType<string>()];
        Task<List<LoadResultOutsideProject>> evaluated = Task.Run(() => PhaseTiming.Time(LoadPhases.ChildEvaluation, () => RecordEvaluations(projectFiles, recorder)), cancellationToken);
        Task<(HashSet<ProjectId> Uncompiled, List<Project> Compiled)> compiled = PhaseTiming.TimeAsync(
            LoadPhases.ChildGenerators,
            async () => await CompileAsync(solution, cancellationToken).ConfigureAwait(false));
        await Task.WhenAll(evaluated, compiled).ConfigureAwait(false);
        List<LoadResultOutsideProject> outside = await evaluated.ConfigureAwait(false);
        (HashSet<ProjectId> uncompiled, List<Project> projectsInOrder) = await compiled.ConfigureAwait(false);
        List<LoadResultProject> projects = await PhaseTiming.TimeAsync(
            LoadPhases.ChildRecord,
            async () => await WriteProjectsAsync(projectsInOrder, uncompiled, paths, recorder, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

        List<LoadResultDiagnostic> diagnostics = [.. warnings.Select(warning => new LoadResultDiagnostic(warning.Kind, warning.Message, warning.Project))];
        return new LoadResult(LoadResult.CurrentSchema, nonce, LoadResultStatus.Ok, Failure: null, [.. paths.Paths], diagnostics, projects, outside);
    }

    public static LoadResult Failed(string nonce, LoadOutcome.Failed failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new LoadResult(LoadResult.CurrentSchema, nonce, LoadResultStatus.Failed, new LoadResultFailure(failure.Reason, failure.RuleId), [], [], [], []);
    }

    public static void Write(LoadResult result, string path)
    {
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, result, LoadResultJsonContext.Default.LoadResult);
    }

    private static async Task<List<LoadResultProject>> WriteProjectsAsync(List<Project> compiled, HashSet<ProjectId> uncompiled, LoadResultPathInterner paths, LoadResultEvaluationRecorder recorder, CancellationToken cancellationToken)
    {
        Dictionary<ProjectId, int> ids = [];
        foreach (Project project in compiled)
        {
            ids[project.Id] = ids.Count;
        }

        List<LoadResultProject> projects = [];
        foreach (Project project in compiled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            projects.Add(uncompiled.Contains(project.Id)
                ? LoadResultProjectWriter.WriteUncompiled(project, ids, paths, recorder)
                : await LoadResultProjectWriter.WriteAsync(project, ids, paths, recorder, cancellationToken).ConfigureAwait(false));
        }

        return projects;
    }

    private static async Task<(HashSet<ProjectId> Uncompiled, List<Project> Compiled)> CompileAsync(Solution solution, CancellationToken cancellationToken)
    {
        HashSet<ProjectId> uncompiled = await PhaseTiming.TimeAsync(
            LoadPhases.ChildGeneratorFree,
            async () => await GeneratorFreeProjects.FindAsync(solution, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        List<Project> compiled = await SolutionCompilations.CompiledProjectsAsync(solution, uncompiled, cancellationToken).ConfigureAwait(false);
        return (uncompiled, compiled);
    }

    // Each project's evaluation, in the solution's order (the writer finds
    // each one recorded; a project with no file path is refused by the
    // writer), then the closure beyond the loaded projects.
    private static List<LoadResultOutsideProject> RecordEvaluations(List<string> projectFiles, LoadResultEvaluationRecorder recorder)
    {
        foreach (string projectFile in projectFiles)
        {
            _ = recorder.Record(projectFile);
        }

        return recorder.Outside(projectFiles);
    }
}
