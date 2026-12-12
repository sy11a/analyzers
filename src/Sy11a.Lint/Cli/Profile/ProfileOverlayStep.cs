using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// 0006 step 4 plan items 11 to 16 (S3e2 wiring + report severities): the
// profile overlay preparation step profile mode runs after
// InjectFileWriter.Write, only when gate.json names a profile. The step's
// contract:
//   - no profile -> a no-profile outcome (null Path, null Hash, null
//     Severities, no problems) so the caller passes null
//     InjectProfileConfigPath / Hash to the build request;
//   - profile id matches a closure package id (case-insensitive) -> a
//     SY-PROFILE problem; the profile and the closure share the same
//     <packages root>/<id lower>/<version>/ folder, and feed mapping
//     would resolve the profile against the closure source rather than
//     the sy11a feed, defeating the fresh-folder story the restore is
//     built around;
//   - profile package restored, manifest parsed, guard passed ->
//     ProfileOverlayWriter.Write produces the on-disk overlay and the
//     returned Path / Hash are what ConfigFileScanner trusts at scan
//     time; Severities is the profile's id -> lower-case severity map
//     from the guard-checked text, the values PolicySeverityLookup reads
//     at level 150 (plan item 16: the on-disk overlay is demoted, so
//     the lookup uses the profile's original severities);
//   - any other failure (restore, manifest, version, guard, IO) -> the
//     accumulated problems from ProfilePackage.RestoreAndCheckAsync.
//
// InjectFileWriter.Write is what surfaces a missing policy globalconfig as
// a SY-MANIFEST failure, so by the time this step runs the policy
// globalconfig is known to be present and the dead "missing globalconfig"
// branch is gone.
//
// The restore lives in <tempRoot>/sy11a-profile-restore (separate from
// the inject's tempRoot children so a wipe of <tempRoot>/build cannot
// reach the restored profile package). The overlay lives in
// <tempRoot>/profile/sy11a.profile.globalconfig per ProfileOverlayWriter; the
// build loads it only through -p:Sy11aInjectProfileGlobalConfig= (#516), which
// the gate passes when this step returned an overlay path.
//
// 0006 step 4 S3h (maintainer 2026-10-19): the profile package is
// restored from the sy11a feed into a FRESH
// <tempRoot>/profile/<id lower>/<version lower>/ on every run, never
// read from the shared global packages folder. The
// `packagesRoot = <tempRoot>/profile` this step prepares is the dir
// the writer then drops the overlay into - both the package restore
// and the overlay file land in the same dir, but the package restore
// is the writer's own output (ProfileOverlayWriter.OverlayFileName).
// ProfilePackage's fresh-dir check refuses any other pre-existing
// entry with SY-PROFILE so a residual directory or an attacker-planted
// entry cannot carry an allowed but unapproved overlay - the gate's
// trust in the profile is the sy11a feed's provenance, not whatever
// bytes happen to sit on the agent's writable disk. Plan item 11.
internal static class ProfileOverlayStep
{
    internal static async Task<ProfileOverlayOutcome> PrepareAsync(
        WorkspaceProfile? profile,
        PolicyResolution resolved,
        string tempRoot,
        string dotnetPath,
        string engineVersion,
        CancellationToken ct)
    {
        if (profile is null)
        {
            return new ProfileOverlayOutcome(Path: null, Hash: null, Problems: []);
        }

        // InjectFileWriter.Write already returned success, so FindPolicyGlobalConfig cannot be null
        // (Write would have returned a SY-MANIFEST problem when the buildTransitive file is missing).
        string policyGlobalConfigPath = InjectFileWriter.FindPolicyGlobalConfig(resolved)!;

        if (TryRefuseClosureIdCollision(profile.Id, resolved.Packages, out ToolProblem? collision))
        {
            return new ProfileOverlayOutcome(
                Path: null,
                Hash: null,
                Problems: [collision!]);
        }

        string restoreDir = Path.Combine(tempRoot, "sy11a-profile-restore");
        _ = Directory.CreateDirectory(restoreDir);

        string packagesRoot = Path.Combine(tempRoot, "profile");

        List<ToolProblem> problems = [];
        ProfilePackageFiles? files = await ProfilePackage.RestoreAndCheckAsync(
            profile,
            policyGlobalConfigPath,
            packagesRoot,
            dotnetPath,
            restoreDir,
            engineVersion,
            problems,
            ct).ConfigureAwait(false);
        if (files is null)
        {
            return new ProfileOverlayOutcome(Path: null, Hash: null, Problems: problems);
        }

        (string? path, string? hash, ToolProblem? writeProblem) = TryWriteOverlay(tempRoot, files.GlobalConfigText);
        if (writeProblem is not null)
        {
            return new ProfileOverlayOutcome(Path: null, Hash: null, Problems: [writeProblem]);
        }

        return new ProfileOverlayOutcome(
            Path: path,
            Hash: hash,
            Problems: [],
            Severities: ProfileGuard.Severities(files.GlobalConfigText));
    }

    // The closure-id collision check: a profile id that matches
    // a PolicyResolution package id shares <packages root>/<id lower>/
    // <version>/ with the closure, and feed mapping would resolve the
    // profile against the closure source rather than the sy11a feed,
    // defeating the fresh-folder story the restore is built around.
    // Comparison is case-insensitive (NuGet ids are). Returns true with
    // the SY-PROFILE problem attached on collision; false (with null
    // `collision`) on no collision. Extracted so the orchestrator method
    // stays under the MA0051 60-line cap.
    private static bool TryRefuseClosureIdCollision(
        string profileId,
        IReadOnlyList<ResolvedPackage> closurePackages,
        out ToolProblem? collision)
    {
        foreach (ResolvedPackage closurePackage in closurePackages)
        {
            if (string.Equals(closurePackage.Package.Id, profileId, StringComparison.OrdinalIgnoreCase))
            {
                collision = new ToolProblem(
                    ProfileProblemIds.Profile,
                    "profile id " + profileId + " is a policy package id; name the profile package something else");
                return true;
            }
        }

        collision = null;
        return false;
    }

    // The writer's failure surface (`IOException` for a refused delete or
    // write, `UnauthorizedAccessException` for no read/write permission,
    // `EncoderFallbackException` for a lone surrogate the writer's strict
    // UTF-8 refuses) must not reach the shared profile prologue's generic
    // catch as SY-INTERNAL; each is a SY-PROFILE refusal named by the writer's own
    // message, in the step's existing problems path. On success the path
    // and hash come straight back; on failure the helper returns the
    // problem and null path / hash so the caller builds the failure
    // outcome. Extracted so the orchestrator method stays under the
    // MA0051 60-line cap.
    private static (string? Path, string? Hash, ToolProblem? Problem) TryWriteOverlay(string tempRoot, string globalConfigText)
    {
        try
        {
            (string path, string hash) = ProfileOverlayWriter.Write(tempRoot, globalConfigText);
            return (path, hash, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EncoderFallbackException)
        {
            return (null, null, new ToolProblem(ProfileProblemIds.Profile, "could not write the profile overlay: " + ex.Message));
        }
    }
}