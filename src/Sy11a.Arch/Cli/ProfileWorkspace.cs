using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// The profile-workspace load (case 0006, R-002, R-050) shared by `init` and
// `diagram` (`check` in step 5 follows). Reads gate.json first, then enforces
// the workspace-must-not-be-inside-the-repository rule (R-001, R-004), and
// nothing is read from or written to the workspace before both checks pass.
// `LoadAsync` returns the settings + the resolved workspace path on success,
// or null after it has already written the `sy11a-arch: <reason>` line and is
// ready to return exit 2. The shared message ("--workspace cannot be combined
// with a target; the target comes from gate.json") lives in
// `ProfileWorkspaceMessages` so `init` and `diagram` print the same line.
internal static class ProfileWorkspace
{
    public static async Task<ProfileWorkspaceSettings?> LoadAsync(string workspace, CancellationToken cancellationToken)
    {
        string workspaceFullPath = Path.GetFullPath(workspace);
        WorkspaceSettings settings;
        try
        {
            settings = await WorkspaceSettings.LoadAsync(
                workspaceFullPath,
                WorkspaceEngine.VersionOf(typeof(ProfileWorkspace).Assembly),
                "sy11a-arch",
                cancellationToken).ConfigureAwait(false);
            WorkspaceLocation.EnsureOutsideRepository(workspaceFullPath, settings.Repository);
        }
        catch (WorkspaceException ex)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync($"sy11a-arch: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        return new ProfileWorkspaceSettings(workspaceFullPath, settings);
    }
}