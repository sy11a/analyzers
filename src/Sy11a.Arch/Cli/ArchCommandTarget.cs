using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Resolves `--target` or `--workspace`, then loads the solution (case
// 0006 R-050). When both options are set it prints the shared
// mutually-exclusive message and returns null (the caller exits 2).
// With `--workspace` set it loads the profile (gate.json, refusal when
// the workspace is inside the repository, R-001/R-004); with
// `--target` it resolves the solution, project file or directory
// (defaults to the current directory, R-001) and loads the repository
// solution.
//
// `Profile` is `workspace is not null`.
internal static class ArchCommandTarget
{
    public static async Task<ArchLoadedContext?> ResolveAsync(
        string? target,
        string? workspace,
        bool gatherUses,
        CancellationToken cancellationToken)
    {
        if (workspace is not null && target is not null)
        {
            await Console.Error.WriteLineAsync(ProfileWorkspaceMessages.WorkspaceAndTargetAreMutuallyExclusive, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (workspace is not null)
        {
            return await LoadProfileAsync(workspace, gatherUses, cancellationToken).ConfigureAwait(false);
        }

        return await LoadInRepositoryAsync(target, gatherUses, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ArchLoadedContext?> LoadInRepositoryAsync(
        string? target,
        bool gatherUses,
        CancellationToken cancellationToken)
    {
        if (await CliTargetRoot.ResolveEntryAsync(target, "sy11a-arch", Console.Error).ConfigureAwait(false) is not { } entry)
        {
            return null;
        }

        LoadCommandResult result = await ArchLoader.LoadAsync(
            entry.TargetFullPath,
            entry.WorkingDirectory,
            entry.RepositoryRoot,
            gatherUses,
            profile: null,
            cancellationToken).ConfigureAwait(false);
        return new ArchLoadedContext(result, entry.WorkingDirectory, entry.RepositoryRoot, Profile: false);
    }

    private static async Task<ArchLoadedContext?> LoadProfileAsync(
        string workspace,
        bool gatherUses,
        CancellationToken cancellationToken)
    {
        ProfileWorkspaceSettings? profile = await ProfileWorkspace.LoadAsync(workspace, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return null;
        }

        string workingDirectory = Directory.GetCurrentDirectory();
        string manifestPath = ManifestLocation.PathFor(profile.Settings.Repository, profile.WorkspaceFullPath);
        LoadCommandResult result = await ArchLoader.LoadAsync(
            profile.Settings.SolutionFullPath,
            workingDirectory,
            profile.Settings.Repository,
            gatherUses,
            profile: new ProfileLoad(manifestPath, profile.Settings.BuildProperties, profile.WorkspaceFullPath),
            cancellationToken).ConfigureAwait(false);
        return new ArchLoadedContext(result, workingDirectory, profile.Settings.Repository, Profile: true);
    }
}
