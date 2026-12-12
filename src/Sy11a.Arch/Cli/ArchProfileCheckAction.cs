using System.CommandLine;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Verdicts;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// `check --changed --workspace <ws>` (case 0006, R-050 to R-053): the gate
// over the operator's changes in a repository the gate does not own. The
// shared prologue (`Sy11a.Gate.Workspace.WorkspaceAction`) guards the
// workspace and loads gate.json; this action holds the arch tool's body:
// the working-tree change, the solution load, the walk and the report.
internal sealed class ArchProfileCheckAction(Option<string?> workspace, Option<string?>? baseRef)
    : WorkspaceAction<ParseResult>(tool: ArchProfileCheck.ErrorReport.Tool, errorReport: ArchProfileCheck.ErrorReport, versionAssembly: typeof(ArchProfileCheck).Assembly)
{
    // The workspace directory and the base-ref override the command line
    // names; the base ref is null when it names none (the prologue then
    // takes gate.json's target branch).
    protected override WorkspaceArguments ReadArguments(ParseResult input)
        => new(input.GetValue(workspace)!, baseRef is null ? null : input.GetValue(baseRef));

    // The arch tool has no exception kinds of its own yet: the mapping is
    // the empty one (the prologue's SY-INTERNAL fallback runs).
    protected override ProfileProblem? MapToolException(Exception exception) => null;

    protected override async Task<int> RunToolAsync(string workspaceFullPath, WorkspaceSettings settings, string baseRef, string toolVersion, CancellationToken ct)
    {
        using WorkspaceRunTempRoot tempRoot = WorkspaceTempRoot.Open(settings.Repository, "sy11a-arch-profile-");

        // Case 0006 R-080: the operator's <ws>/verdicts.yaml is read
        // BEFORE the solution load (a malformed file fails the run
        // with SY-WORKSPACE, exit 2, exactly like a malformed
        // gate.json). The file is read from the workspace in place;
        // the gate never writes it (R-082) and never reads
        // verdicts.proposed.yaml.
        IReadOnlyList<VerdictEntry> verdictEntries = ReadVerdictsOrFail(workspaceFullPath, baseRef, toolVersion, out int? readFailure);
        if (readFailure is not null)
        {
            return readFailure.Value;
        }

        WorkingTreeChange change = await WorkspaceChange.ComputeAsync(settings.Repository, baseRef, tempRoot.FullPath, ct).ConfigureAwait(false);

        // R-050: the loader brings up the solution gate.json names AND the
        // manifest, which lives at the workspace in profile mode (not the
        // repository root). gate.json's build.properties ride along so the
        // restore / MSBuildWorkspace honour them. `gatherUses` is false
        // because the walk below produces the only use set the profile
        // report consumes, and UseCollector would otherwise walk every
        // non-generated tree of every project.
        LoadCommandResult loaded = await ArchLoader.LoadAsync(
            settings.SolutionFullPath,
            Directory.GetCurrentDirectory(),
            settings.Repository,
            gatherUses: false,
            profile: new ProfileLoad(ManifestLocation.PathFor(settings.Repository, workspaceFullPath), settings.BuildProperties, workspaceFullPath),
            ct).ConfigureAwait(false);
        if (loaded is LoadCommandResult.Failed loadFailure)
        {
            ProfileProblem problem = ToProfileProblem(loadFailure);
            return ArchProfileCheck.ErrorReport.WriteErrorReport(workspaceFullPath, change.BaseRef, change.BaseSha, toolVersion, [problem]);
        }

        LoadCommandResult.Ready ready = (LoadCommandResult.Ready)loaded;
        ArchProfileWalkResult walked = await ArchProfileWalk.WalkAsync(
            ready,
            change,
            settings.Repository,
            ct).ConfigureAwait(false);
        ArchProfileVerdictPass? verdictPass = ArchProfileVerdictPass.RunIfNeeded(
            verdictEntries,
            ready.Loaded.Projects,
            settings.Repository,
            ArchProfileReportBuilder.BlockingFindings(walked, change));
        ProfileReport report = ArchProfileReportBuilder.Build(walked, change, toolVersion, WorkspaceErrorReport.CreatedUtc(), ArchProfileCheck.ErrorReport.Tool.Name, verdictPass);
        return ArchProfileCheck.ErrorReport.WriteReport(workspaceFullPath, report);
    }

    // Shared verdict-file read; see VerdictFile.TryReadWorkspace.
    private static IReadOnlyList<VerdictEntry> ReadVerdictsOrFail(
        string workspaceFullPath, string baseRef, string toolVersion, out int? failureExitCode)
        => ArchProfileCheck.ErrorReport.ReadOrFail(workspaceFullPath, baseRef, toolVersion, static (string ws, out IReadOnlyList<VerdictEntry> entries, out string? error) => VerdictFile.TryReadWorkspace(ws, out entries, out error), out failureExitCode);

    // Maps `ArchLoader`'s `LoadCommandResult.Failed` to one of the
    // profile-mode problem codes: SY-MANIFEST when the failure is about
    // the manifest (a missing or invalid `<ws>/architecture.yaml`),
    // SY-SANDBOX when the load's restore sandbox or build-host pin refused
    // the run (#1369), SY-LOAD otherwise. A `SY-POLICYVERSION` cannot occur in profile
    // mode - the loader skips the policy-version check when a profile
    // is given - so it maps through as SY-LOAD if it ever does.
    private static ProfileProblem ToProfileProblem(LoadCommandResult.Failed failure)
        => new(failure.ProblemId is "SY-MANIFEST" or LoadOutcome.SandboxRuleId ? failure.ProblemId : "SY-LOAD", failure.Detail);
}
