using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// The error-report writers of lint's profile-mode commands. Each command owns
// one: `check` writes `*-check.json` pairs under the descriptor named
// "sy11a-lint", the census writes `*-census.json` pairs under "sy11a-lint
// check --census" (the census is a mode of check now, #1229), so a census
// error neither counts toward check's last-N pruning nor reads as a check
// report (#494 item 4). Both forward to the gate-side WorkspaceErrorReport
// with `reportTool: null` (keeps lint's JSON byte-identical to today).
internal static class ProfileErrorReport
{
    internal static WorkspaceErrorReport Check { get; } = new(ProfileReportWriter.Tool, reportTool: null);

    internal static WorkspaceErrorReport Census { get; } = new(ProfileReportWriter.CensusTool, reportTool: null);

    // The lint's own exception kinds, mapped to the profile-mode problem
    // codes: `ProfileException` is a SY-WORKSPACE, `TrustFailureException`
    // a SY-TRUST. One copy, called directly by the two lint commands
    // (the check action and the census action) - the shared prologue
    // asks the command for the mapping when an exception reaches its
    // catch-all arm.
    internal static ProfileProblem? MapLintException(Exception ex)
    {
        return ex switch
        {
            ProfileException => new ProfileProblem("SY-WORKSPACE", ex.Message),
            TrustFailureException => new ProfileProblem("SY-TRUST", ex.Message),
            _ => null,
        };
    }
}
