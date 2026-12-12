using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// Loads a solution (or single project, or the several targets of `debt A
// B`) without running any repository code in this process (#1369 S2b,
// #1377, #1383). The shared `BuildEntryFile.Resolve` helper turns a CLI
// target that may be a directory into the one .sln/.slnx/.slnf or `*.*proj`
// file it points at (the same rule `dotnet build <dir>` uses, #381); then,
// under ONE sandbox decision per load (RestoreRunner.DecideSandboxAsync):
//   1. `dotnet restore` of each target in the gate's build sandbox
//      (RestoreRunner, ToolRestoreSandbox), into the load's own packages
//      folder, with the host's packages root as NuGet's read-only fallback
//      folder (ToolPackages, #1369 S3);
//   2. the load child, `sy11a-arch __load`, in the build sandbox
//      (LoadChildRunner, ToolLoadSandbox): MSBuildLocator on the one SDK
//      every directory of the load resolves to (#1383), the MSBuildWorkspace
//      design-time build, the projects' compilations (the source generators
//      run there, and only there) and the project evaluation; it writes one
//      load result per target;
//   3. the parent reads each result as hostile input (LoadResultReader) and
//      rebuilds the Solution from it (SolutionRebuilder): metadata-only
//      references, the generators' recorded output replayed by the gate's
//      own generator, and the recorded evaluation (IProjectEvaluation).
// Around the steps that run repository code (1 and 2) the parent pins the
// working tree and architecture.yaml before them and refuses the load as
// SY-SANDBOX when they changed it (RepositoryPin, #1419), so the gate never
// judges a manifest or a source that code rewrote.
// This process loads neither Microsoft.Build nor MSBuildWorkspace, and runs
// no generator a load result names. On Linux nothing falls back to a host
// load: no usable bwrap, a plan that cannot be built, a child that failed or
// a result that fails a check is exit 2 (SY-SANDBOX or SY-LOAD, plan section
// 1.3). Off Linux (ruling Q1) the same steps run unsandboxed and say so.
//
// The load owns its packages folder (#1369 S3): RestoreRunner.DecideAsync
// creates it with the sandbox decision, and it is deleted once the load
// child's answer was read and rebuilt (the rebuild has read the metadata
// references by then), so no package a restore wrote reaches another run or
// another repository.
//
// What stays open (decision 0009): a well-formed but understated result -
// the design-time build reporting fewer documents than the real build - is
// accepted (Q4).
internal static class SolutionLoader
{
    private const string IsTestProjectOption = "build_property.IsTestProject";
    private const string IsTestingPlatformApplicationOption = "build_property.IsTestingPlatformApplication";

    // Repository mode (case 0004): every pre-profile caller passes
    // `globalProperties: null`, so the restore and the design-time build run
    // without -p: switches. Profile mode (case 0006, R-002) passes the build
    // properties from gate.json. `repositoryRoot` is the repository the
    // target belongs to: the sandbox resolves bwrap against it and binds it
    // writable (#1369). `workspace` is the profile workspace
    // (`--workspace`), which the restore and the load sandboxes bind
    // read-only (#1447, ProfileWorkspaceBind); every caller names it, null
    // in repository mode, so no profile caller can drop the bind by
    // leaving it out.
    public static async Task<LoadOutcome> LoadAsync(string targetFullPath, string workingDirectory, string repositoryRoot, IReadOnlyDictionary<string, string>? globalProperties, string? workspace, CancellationToken cancellationToken)
        => First(await LoadAllAsync([targetFullPath], workingDirectory, repositoryRoot, globalProperties, pinnedWorkspaceFiles: [], workspace, cancellationToken).ConfigureAwait(false));

    // Profile mode (#1419): the load of `LoadAsync`, with the profile
    // workspace's files held by the repository pin too
    // (ProfileLoad.PinnedWorkspaceFiles), and the workspace bound
    // read-only (#1447).
    public static async Task<LoadOutcome> LoadProfileAsync(string targetFullPath, string workingDirectory, string repositoryRoot, ProfileLoad profile, CancellationToken cancellationToken)
        => First(await LoadAllAsync([targetFullPath], workingDirectory, repositoryRoot, profile.BuildProperties, profile.PinnedWorkspaceFiles, profile.Workspace, cancellationToken).ConfigureAwait(false));

    // Every target in one load child (DebtTargetLoader, `debt A B`): one
    // MSBuild for the whole load, and one failure fails the batch.
    // `pinnedWorkspaceFiles` are absolute paths outside the repository the
    // pin holds as well (profile mode); empty otherwise.
    public static async Task<LoadBatchOutcome> LoadAllAsync(IReadOnlyList<string> targets, string workingDirectory, string repositoryRoot, IReadOnlyDictionary<string, string>? globalProperties, IReadOnlyList<string> pinnedWorkspaceFiles, string? workspace, CancellationToken cancellationToken)
    {
        List<string> entryFiles = [];
        foreach (string target in targets)
        {
            // A directory target resolves to its one solution or project file (#381).
            LoadOutcome.Failed? resolveFailure = TryResolve(target, out string resolved);
            if (resolveFailure is not null)
            {
                return LoadBatchOutcome.Of(resolveFailure);
            }

            entryFiles.Add(resolved);
        }

        (LoadSandboxDecision decided, ToolPackages? packages) = await PhaseTiming.TimeAsync(LoadPhases.Sandbox, async () => await RestoreRunner.DecideAsync(repositoryRoot, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        if (decided.Refusal is { } refusal)
        {
            return LoadBatchOutcome.Of(refusal);
        }

        try
        {
            LoadChildInvocation invocation = new(entryFiles, workingDirectory, repositoryRoot, globalProperties, decided.BubblewrapPath, packages, workspace);
            return await RestoreAndLoadAsync(invocation, decided with { Workspace = workspace, }, pinnedWorkspaceFiles, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ToolRestoreRun.DeleteRunFolder(packages);
        }
    }

    // The one target's outcome of a one-target batch.
    private static LoadOutcome First(LoadBatchOutcome batch)
        => batch.Failure ?? (LoadOutcome)batch.Loaded[0];

    private static LoadOutcome.Failed? TryResolve(string targetFullPath, out string resolvedTarget)
    {
        try
        {
            resolvedTarget = BuildEntryFile.Resolve(targetFullPath);
            return null;
        }
        catch (AffectedException ex)
        {
            resolvedTarget = string.Empty;
            return new LoadOutcome.Failed(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            resolvedTarget = string.Empty;
            return new LoadOutcome.Failed($"could not open {targetFullPath}: {ex.Message}");
        }
    }

    // #1355: resolves each recorded diagnostic's ProjectId to the name of that
    // project in the loaded solution; no id, or an id the solution does not
    // hold, leaves Project null. Order and kind/message are kept as recorded.
    // The load child names its workspace's warnings with it.
    internal static IEnumerable<LoadDiagnostic> WithProjectNames(IEnumerable<(LoadDiagnosticKind Kind, string Message, ProjectId? ProjectId)> recorded, Solution solution)
    {
        foreach ((LoadDiagnosticKind kind, string message, ProjectId? projectId) in recorded)
        {
            string? project = projectId is null ? null : solution.GetProject(projectId)?.Name;
            yield return new LoadDiagnostic(kind, message, project);
        }
    }

    // #1317: a non-C# project in the loaded solution is a load failure with
    // the wording the Roslyn 5.0 workspace Failure diagnostic carried, so the
    // message still names the project file. Without this check the loader
    // silently skipped the project, and a solution the gate had only partly
    // loaded passed `check` and `init`. The load child fails its load with
    // it; the parent refuses a non-C# project in a result on its own too
    // (LoadResultProjectCheck).
    internal static IEnumerable<LoadDiagnostic> UnsupportedLanguageFailures(IEnumerable<(string Language, string? FilePath, string Name)> projects)
    {
        foreach ((string language, string? filePath, string name) in projects)
        {
            if (!string.Equals(language, LanguageNames.CSharp, StringComparison.Ordinal))
            {
                yield return new LoadDiagnostic(
                    LoadDiagnosticKind.Failure,
                    $"Cannot open project '{filePath ?? name}' because the language '{language}' is not supported");
            }
        }
    }

    // The LoadedSolution of a rebuilt Solution (SolutionRebuilder): every
    // project compiled (the replay generator runs here, nothing else) and
    // classified (IsTestProject) from its analyzer config options, carrying
    // the load result's recorded evaluation.
    internal static async Task<LoadedSolution> BuildLoadedSolutionAsync(Solution solution, string? packagesFolder, IProjectEvaluation evaluation, CancellationToken cancellationToken)
    {
        List<Project> compiled = await SolutionCompilations.CompiledProjectsAsync(solution, uncompiled: [], cancellationToken).ConfigureAwait(false);
        Dictionary<ProjectId, LoadedProject> byId = [];
        List<ProjectId> order = [];
        foreach (Project project in compiled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            if (compilation is null)
            {
                continue;
            }

            bool isTestProject = IsTestProject(project);
            byId[project.Id] = new LoadedProject(
                Name: project.Name,
                FilePath: project.FilePath ?? string.Empty,
                AssemblyName: project.AssemblyName ?? project.Name,
                IsTestProject: isTestProject,
                ProjectId: project.Id,
                Compilation: compilation);
            order.Add(project.Id);
        }

        List<LoadedProject> projects = [.. order.Select(id => byId[id])];
        return new LoadedSolution(solution, projects, packagesFolder) { Evaluation = evaluation };
    }

    private static bool IsTestProject(Project project)
    {
        AnalyzerConfigOptions options = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
        return (options.TryGetValue(IsTestProjectOption, out string? value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
            || (options.TryGetValue(IsTestingPlatformApplicationOption, out value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
    }

    // The steps that run repository code, under the load's decision:
    // #1419, the tree is pinned before the first one and held to the pin
    // after the last one (RepositoryPin, which times both as their own
    // phases); then each target's restore into the invocation's packages,
    // and the load child.
    private static async Task<LoadBatchOutcome> RestoreAndLoadAsync(LoadChildInvocation invocation, LoadSandboxDecision decision, IReadOnlyList<string> pinnedWorkspaceFiles, CancellationToken cancellationToken)
    {
        RepositoryPin pin = (await RepositoryPin.TakeAsync(invocation.RepositoryRoot, cancellationToken).ConfigureAwait(false)).Holding(pinnedWorkspaceFiles, cancellationToken);
        if (pin.Failure is { } pinFailure)
        {
            return LoadBatchOutcome.Of(pinFailure);
        }

        foreach (string entryFile in invocation.EntryFiles)
        {
            RestoreRunner.RestoreOutcome restore = await PhaseTiming.TimeAsync(
                LoadPhases.Restore,
                async () => await RestoreRunner.RunAsync(entryFile, invocation.WorkingDirectory, invocation.RepositoryRoot, invocation.GlobalProperties, decision, invocation.Packages, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            if (restore.Failure is not null)
            {
                return LoadBatchOutcome.Of(restore.Failure);
            }
        }

        LoadBatchOutcome loaded = await LoadChildRunner.RunAsync(invocation, cancellationToken).ConfigureAwait(false);
        return pin.Check(loaded, cancellationToken);
    }
}
