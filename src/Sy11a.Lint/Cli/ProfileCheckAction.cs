using System.CommandLine;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.Cli;

// `check --changed --workspace <ws>` (#293, R-001 to R-012, step 1): the
// gate over the operator's changes in a repository the gate does not own.
// The shared prologue (`Sy11a.Gate.Workspace.WorkspaceAction`) loads
// gate.json, computes the change from merge-base(HEAD, base) to the
// working tree (R-010) and guards the workspace; this action runs the
// trusted pipeline `check --full` uses - CheckPipeline, never a copy of it
// - over the solution gate.json names, so the expected-projects check
// (SY-NOTBUILT), the one retry and the finalisation behave exactly as in
// --full. The build sequence itself is the shared step `ProfileBuild`
// (case 0006 step 3) that the census runs too; the finalisation is
// `ProfileReportFinalizer`'s. The findings are classified against the
// changed lines (R-011) and written as the profile report into <ws>/reports
// (R-004/R-005). Nothing but the build's own bin/obj is ever written into
// the repository's tree, and there is never a fallback to a full run.
internal sealed class ProfileCheckAction(Option<string?> workspace, Option<string?>? baseRef)
    : WorkspaceAction<ParseResult>(tool: ProfileErrorReport.Check.Tool, errorReport: ProfileErrorReport.Check, versionAssembly: typeof(ProfileErrorReport).Assembly)
{
    // The workspace directory and the base-ref override the command line
    // names; the base ref is null when it names none (the prologue then
    // takes gate.json's target branch).
    protected override WorkspaceArguments ReadArguments(ParseResult input)
        => new(input.GetValue(workspace)!, baseRef is null ? null : input.GetValue(baseRef));

    // The lint's own exception kinds (ProfileException, TrustFailureException)
    // map to the profile-mode problem codes; anything else is the
    // SY-INTERNAL fallback of the prologue.
    protected override ProfileProblem? MapToolException(Exception exception)
        => ProfileErrorReport.MapLintException(exception);

    protected override async Task<int> RunToolAsync(string workspaceFullPath, WorkspaceSettings settings, string baseRef, string toolVersion, CancellationToken ct)
    {
        // Case 0006 R-080: the operator's <ws>/verdicts.yaml is read BEFORE
        // the build (a malformed file fails the run with SY-WORKSPACE, exit 2,
        // exactly like a malformed gate.json). The file is read from the
        // workspace in place; the gate never writes it (R-082) and never
        // reads verdicts.proposed.yaml.
        ProfileVerdicts verdicts = ProfileVerdicts.ReadOrFail(workspaceFullPath, baseRef, toolVersion, out int? readFailure);
        if (readFailure is not null)
        {
            return readFailure.Value;
        }

        // The inject targets file lives next to the assembly (Sy11a.Lint.csproj
        // packs it under tools/, same shape as sy11a-lint.targets). It drives
        // both hook properties on the build; the graph read below keeps
        // sy11a-lint.targets (a project-graph read does not need the policy
        // code path).
        string injectTargetsPath = ProfileBuild.RequireTargetsFile("sy11a.inject.targets");
        _ = ProfileBuild.RequireTargetsFile("sy11a-lint.targets");

        // Case 0006 step 3: the build sequence is the shared step
        // `ProfileBuild` (targets files, temp root, change, trust, inject,
        // CheckPipeline) that the census runs too - never a copy. Its error
        // reports are written; its Exit carries the exit code to return. The
        // finalisation runs inside the temp root's lifetime, so the verified
        // policy copies under the temp root are still on disk when
        // PolicySeverityLookup.Build verifies them (K1, plan-step3); this
        // action owns the temp-root lifetime.
        //
        // 0006 step 4 plan item 16 (report severities): built.ProfileSeverities
        // is forwarded to `ProfileReportFinalizer.FinalizeAsync`, which feeds
        // it to `PolicySeverityLookup.Build`. The on-disk overlay is demoted
        // (error -> warning) so it cannot be read for the original severities;
        // the lookup gets the profile's id -> severity map from the guard-
        // checked text the overlay writer received.
        using WorkspaceRunTempRoot tempRoot = WorkspaceTempRoot.Open(settings.Repository, "sy11a-profile-");
        ProfileBuildOutcome outcome = await ProfileBuild.RunBuildAsync(
            workspaceFullPath, settings, ProfileErrorReport.Check, tempRoot.FullPath, injectTargetsPath, baseRef, mode: "changed",
            toolVersion, profile: settings.Profile, ct).ConfigureAwait(false);
        if (outcome is not ProfileBuildOutcome.Built built)
        {
            return ((ProfileBuildOutcome.Exit)outcome).ExitCode;
        }

        return await ProfileReportFinalizer.FinalizeAsync(
            workspaceFullPath, settings, built.Change, built.Report, built.Evidence, built.Inject,
            verdicts.Entries, toolVersion, profileSeverities: built.ProfileSeverities, ct).ConfigureAwait(false);
    }
}
