using System.CommandLine;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.Cli;

// The census mode (R-030, plan-step3 K1+K2): the full analysis once
// over the whole repository, then the day's census file and the advisory
// draft profile. The shared prologue (`Sy11a.Gate.Workspace.WorkspaceAction`)
// guards the workspace and loads gate.json; this action runs the shared
// build step (`ProfileBuild`, mode "census") and the census's own
// post-build body inside the temp root's lifetime (K1).
//
// The base ref is gate.json's target branch: the census does not use the
// change itself (it counts the whole repository, not the diff), but the
// shared build step still computes it against that ref - a target branch
// missing locally fails the census with SY-GIT, like every profile run
// (K1 minor 5, #494). The census command line names no base ref.
//
// The workspace is the check command's own option (#1229): the census is a
// mode of check now, so the option - not its value - is what the action
// takes; the value is read from the parse, where --census with --workspace
// guarantees it.
internal sealed class CensusAction(Option<string?> workspace, TimeProvider clock)
    : WorkspaceAction<ParseResult>(tool: ProfileErrorReport.Census.Tool, errorReport: ProfileErrorReport.Census, versionAssembly: typeof(ProfileErrorReport).Assembly)
{
    // The workspace directory the command line names; the base ref is null
    // (the prologue takes gate.json's target branch).
    protected override WorkspaceArguments ReadArguments(ParseResult input)
        => new(input.GetValue(workspace)!, BaseRef: null);

    // The lint's own exception kinds (ProfileException, TrustFailureException)
    // map to the profile-mode problem codes; anything else is the
    // SY-INTERNAL fallback of the prologue.
    protected override ProfileProblem? MapToolException(Exception exception)
        => ProfileErrorReport.MapLintException(exception);

    protected override async Task<int> RunToolAsync(string workspaceFullPath, WorkspaceSettings settings, string baseRef, string toolVersion, CancellationToken ct)
    {
        // The inject targets file lives next to the assembly (Sy11a.Lint.csproj
        // packs it under tools/, same shape as sy11a-lint.targets). It drives
        // both hook properties on the build; the graph read below keeps
        // sy11a-lint.targets (a project-graph read does not need the policy
        // code path).
        string injectTargetsPath = ProfileBuild.RequireTargetsFile("sy11a.inject.targets");
        _ = ProfileBuild.RequireTargetsFile("sy11a-lint.targets");

        // The build sequence is the shared step `ProfileBuild` - never a
        // copy. Its Exit already wrote its error report; the census returns
        // its code untouched. The post-build steps (problems check, evidence
        // check, compilations, write) run inside the temp root's lifetime
        // (K1, plan-step3): the finaliser reads the verified policy copies
        // under the temp root, and those copies are gone the moment the
        // temp root is deleted - this action owns that lifetime.
        //
        // 0006 step 4 plan item 17 (S3l, review 2026-10-19): the
        // census measures the bare policy and never restores, guards or
        // reads the profile package. Measuring through the overlay would be
        // circular (the census drafts the profile, K4): a broken profile
        // must not block the census that repairs it. The overlay applies to
        // `check` only (review 2026-10-19).
        using WorkspaceRunTempRoot tempRoot = WorkspaceTempRoot.Open(settings.Repository, "sy11a-profile-");
        ProfileBuildOutcome outcome = await ProfileBuild.RunBuildAsync(
            workspaceFullPath, settings, ProfileErrorReport.Census, tempRoot.FullPath, injectTargetsPath, baseRef, mode: "census",
            toolVersion, profile: null, ct).ConfigureAwait(false);
        if (outcome is not ProfileBuildOutcome.Built built)
        {
            return ((ProfileBuildOutcome.Exit)outcome).ExitCode;
        }

        return await ProfileCensus.RunCensusWithBuiltAsync(
            workspaceFullPath, settings, baseRef, toolVersion, clock, built, ct).ConfigureAwait(false);
    }
}
