using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// 0006 step 4 plan items 10 to 14, S3h (maintainer 2026-10-19): the
// profile package the operator names in gate.json is restored from the
// sy11a feed into a fresh <tempRoot>/profile/<id lower>/<version lower>/
// on every run, never read from the shared global packages folder. The
// guard only refuses what the profile rules forbid; a planted copy in
// the global folder could carry an allowed but unapproved overlay, and
// only feed provenance prevents that. The restore uses
// InjectPackages.RestoreIntoAsync (no exists-skip) with
// -p:RestorePackagesPath=<packagesRoot>; the package's bytes are read
// once, decoded as strict UTF-8, and never re-read. There is no hash
// pin (plan item 11, maintainer 2026-10-18): the guard is the control,
// not a hash. A profile that survived a swap of its own bytes is a
// profile whose lines all pass the guard, which is no more than a valid
// profile could do.
//
// S3c2: the restore and the manifest read both require profile.id /
// profile.version to match WorkspaceProfile.Validate's NuGet id and strict
// MAJOR.MINOR.PATCH[-prerelease] grammars. WorkspaceSettings already gated
// the same grammar when it loaded gate.json, so under normal runs the
// check is a no-op. The re-validation here is defence in depth: a path
// that bypassed WorkspaceSettings (a tampered WorkspaceProfile instance
// from a future caller) cannot reach InjectPackages, whose restore
// project is built from the same id / version strings.
internal static class ProfilePackage
{
    // The two package files the gate reads. Anything else in the package is
    // ignored (plan item 10): its `build/` and `buildTransitive/` folders are
    // never imported.
    private const string ManifestFileName = "sy11a-profile.json";
    private const string GlobalConfigFileName = "profile.globalconfig";

    // One stat helper for the file and directory checks: the
    // IOException + UnauthorizedAccessException catch pair is folded
    // here so every call site gets one refusal problem with the same
    // ProfileProblemIds.Profile id. The IO that hits the filesystem
    // (FileInfo property reads, File.ReadAllBytes,
    // Directory.EnumerateFileSystemEntries) sits inside the try - `new
    // FileInfo` by itself does no IO, so the older catches around it
    // were almost dead and only the property reads can throw. The prefix
    // is the human-readable name the refusal surfaces (the file name,
    // the packages root, ...); the exception's message is appended
    // after it. Returns true on a clean IO; false on a refusal (the
    // problem is appended). The call sites capture the IO result in a
    // local the lambda assigns and add their own success-but-failure
    // problem when the IO succeeded but the result is wrong (a
    // directory at a file's name, a missing file).
    private static bool TryStat(string messagePrefix, Action action, List<ToolProblem> problems)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, messagePrefix + ex.Message));
            return false;
        }
    }

    // The orchestrator. Each step short-circuits on a problem and the
    // method returns null; the caller routes the accumulated problems to
    // the report. The package directory's existence is not enough on its
    // own - the foreign-dir check is the same one the inject uses, the
    // manifest is the schema gate, the policy version is the
    // `MinimumPolicyVersion <= policyVersion <= engineVersion` range, and
    // the guard is the per-line refusal. All four must pass.
    //
    // S3c2: the very first gate is `WorkspaceProfile.Validate` - the same
    // NuGet id + strict MAJOR.MINOR.PATCH[-prerelease] grammars gate.json
    // already ran, re-run here as defence in depth. The restore (right
    // after) then runs the source-shape check InjectPackages runs
    // against the five closure packages (<packages root>/<id lower>/
    // <version>): the profile package is restored into the same shape
    // by the same code path, so the same gate fits. A failure here
    // becomes a `ProfileProblemIds.Profile` problem and the package is
    // skipped.
    //
    // S3h: `packagesRoot` is a per-run tempRoot subdirectory
    // (<tempRoot>/profile/) ProfileOverlayStep prepares, not the trust
    // packages root. The packagesRoot is checked for pre-existing entries
    // before the restore runs - the overlay file the writer puts there
    // later is the one allowed exception; anything else is SY-PROFILE.
    // The trust packages folder is no longer read for the profile at all.
    internal static async Task<ProfilePackageFiles?> RestoreAndCheckAsync(
        WorkspaceProfile profile,
        string policyGlobalConfigPath,
        string packagesRoot,
        string dotnetPath,
        string restoreDir,
        string engineVersion,
        List<ToolProblem> problems,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(packagesRoot);
        ArgumentNullException.ThrowIfNull(problems);

        string? validationError = WorkspaceProfile.Validate(profile.Id, profile.Version);
        if (validationError is not null)
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, validationError));
            return null;
        }

        if (!TryEnsureFreshPackagesRoot(packagesRoot, problems))
        {
            return null;
        }

        string packageDir = Path.Combine(packagesRoot, profile.Id.ToLowerInvariant(), profile.Version.ToLowerInvariant());

        return await TryRestoreProfilePackageAsync(profile, packageDir, packagesRoot, dotnetPath, restoreDir, problems, ct).ConfigureAwait(false)
            ? ContinueAfterRestore(packageDir, policyGlobalConfigPath, engineVersion, problems)
            : null;
    }

    // The packagesRoot must be fresh: it may not pre-exist with any
    // entry other than the overlay file the writer puts there later.
    // A residual directory from a previous run, or any other entry
    // (an unrelated file, an attacker-planted copy of the package,
    // a leftover sub-folder), is refused with SY-PROFILE. The check
    // is symmetric with the overlay file path the writer uses: the
    // packagesRoot is <tempRoot>/profile/, the overlay lives at
    // <tempRoot>/profile/sy11a.profile.globalconfig. In a fresh run
    // the dir does not exist; the check is the guard for the case
    // where the directory persists across runs (tempRoot left over)
    // or a future caller planted content there before the restore.
    private static bool TryEnsureFreshPackagesRoot(
        string packagesRoot,
        List<ToolProblem> problems)
    {
        if (!Directory.Exists(packagesRoot))
        {
            return true;
        }

        IEnumerable<string>? entries = null;
        if (!TryStat(
            $"the profile packages root {packagesRoot} could not be enumerated: ",
            () => entries = Directory.EnumerateFileSystemEntries(packagesRoot),
            problems))
        {
            return false;
        }

        foreach (string entry in entries!)
        {
            if (string.Equals(Path.GetFileName(entry), ProfileOverlayWriter.OverlayFileName, StringComparison.Ordinal))
            {
                if (!IsOverlayRegularFile(entry, packagesRoot, problems))
                {
                    return false;
                }

                continue;
            }

            problems.Add(new ToolProblem(ProfileProblemIds.Profile,
                $"the profile packages root {packagesRoot} has a pre-existing entry {entry} other than the overlay file; refusing"));
            return false;
        }

        return true;
    }

    // The overlay name is only tolerated as a regular file that is not a
    // symbolic link. A directory, a symlink (LinkTarget non-null), or
    // anything that stat did not classify as a file (info.Exists false)
    // is the same SY-PROFILE refusal as a foreign entry: anything but a
    // regular file the writer can overwrite would let a planted entry
    // influence what the build reads from the overlay path. Returns
    // true when the entry is accepted, false (with a SY-PROFILE problem
    // appended) when it is refused; the kept method body fits inside
    // the MA0051 60-line cap.
    private static bool IsOverlayRegularFile(
        string entry,
        string packagesRoot,
        List<ToolProblem> problems)
    {
        bool isRegular = false;
        if (!TryStat(
            $"the profile packages root {packagesRoot} has an entry {entry} at the overlay name that could not be checked: ",
            () =>
            {
                FileInfo info = new(entry);
                isRegular = info.Exists && info.LinkTarget is null;
            },
            problems))
        {
            return false;
        }

        if (isRegular)
        {
            return true;
        }

        problems.Add(new ToolProblem(ProfileProblemIds.Profile,
            $"the profile packages root {packagesRoot} has an entry {entry} at the overlay name that is not a regular file; refusing"));
        return false;
    }

    // The post-restore checks (manifest read, manifest parse + version,
    // policy severity lookup, per-line guard). Kept in a separate method
    // so the orchestrator body stays under the MA0051 60-line cap; the
    // whole method reads as "Validate, Restore, then Read+Parse+Check",
    // one step per short line. Synchronous: every helper it calls is
    // synchronous and the cancellation token has no consumer here. The
    // orchestrator's async signature is unchanged.
    private static ProfilePackageFiles? ContinueAfterRestore(
        string packageDir,
        string policyGlobalConfigPath,
        string engineVersion,
        List<ToolProblem> problems)
    {
        if (!TryReadProfileFiles(packageDir, out string manifestText, out string globalConfigText, problems))
        {
            return null;
        }

        if (!TryParseManifestAndVersion(packageDir, manifestText, engineVersion, problems))
        {
            return null;
        }

        if (!TryBuildPolicySeverityOf(policyGlobalConfigPath, problems, out Func<string, string?>? policySeverityOf))
        {
            return null;
        }

        if (!TryCheckProfileGuard(packageDir, globalConfigText, policySeverityOf!, problems))
        {
            return null;
        }

        return new ProfilePackageFiles(packageDir, globalConfigText);
    }

    // Restore the missing package into <packages root>/<id lower>/<version>/,
    // then refuse any package whose resolved path is not under the same
    // packages root, then re-run the source-shape gate the policy closure
    // uses. The restore already added its own problem (SY-PACKAGES) on
    // failure; the foreign-dir and shape checks each add a SY-TRUST problem.
    // All three are exit-2 codes the caller's profile report writes as-is;
    // a shape miss of the restored package is a trust problem, not a
    // profile-fix problem, so the SY-TRUST id stays.
    //
    // S3c2: the shape gate is the same one InjectPackages runs in its own
    // policy-close path (`<packages root>/<id lower>/<version>` on disk,
    // no symlink escape). The profile package is restored into that same
    // shape by the same code path, so the same gate fits; the SY-TRUST
    // problem id is the same one the closure path produces.
    //
    // S3h: the packages root here is the per-run temp packages root
    // (<tempRoot>/profile/), not the trust packages root. The restore
    // uses RestoreIntoAsync (no exists-skip), so a planted copy of the
    // profile in the trust packages folder is never read. The foreign-
    // dir and shape checks are the same InjectPackages helpers the
    // closure path uses; the difference is the root they resolve
    // against.
    private static async Task<bool> TryRestoreProfilePackageAsync(
        WorkspaceProfile profile,
        string packageDir,
        string packagesRoot,
        string dotnetPath,
        string restoreDir,
        List<ToolProblem> problems,
        CancellationToken ct)
    {
        // NuGet versions are case-insensitive: the package dir is
        // `<id lower>/<version lower>` and VerifySourceShape's expected
        // path uses the version as written. Build the PolicyPackage with
        // the lowercased version so restore, package dir and shape check
        // all line up on one lowercased form. The SY-PACKAGES messages
        // keep the version the operator wrote in gate.json
        // (`profile.Version`) so the operator can recognise the same
        // string they pasted; the restore itself lines up on the
        // lowercased form (plan item 11, maintainer 2026-10-19).
        PolicyPackage policyPackage = new(profile.Id, profile.Version.ToLowerInvariant());

        string? restoreError = await InjectPackages.RestoreIntoAsync(
            policyPackage,
            packagesRoot,
            dotnetPath,
            restoreDir,
            profile.Id,
            ct).ConfigureAwait(false);
        if (restoreError is not null)
        {
            problems.Add(new ToolProblem("SY-PACKAGES", $"{policyPackage.Id} {profile.Version}: {restoreError}"));
            return false;
        }

        if (!Directory.Exists(packageDir))
        {
            problems.Add(new ToolProblem("SY-PACKAGES",
                $"{policyPackage.Id} {profile.Version}: restore produced no package directory at {packageDir}"));
            return false;
        }

        if (!InjectPackages.RefuseForeignPackageDir(policyPackage, packagesRoot, packageDir, problems))
        {
            return false;
        }

        return InjectPackages.VerifySourceShape(policyPackage, packagesRoot, packageDir, problems);
    }

    // Reads both package files once as bytes and decodes them as strict
    // UTF-8. The overlay is written from the decoded text this method
    // returns, never re-read from the package folder (plan item 11): the
    // gate keeps a single read of every package file, so a swap of the
    // package bytes between read and overlay write would carry the guard-
    // approved text, not the new bytes.
    private static bool TryReadProfileFiles(
        string packageDir,
        out string manifestText,
        out string globalConfigText,
        List<ToolProblem> problems)
    {
        if (!TryReadPackageFile(packageDir, ManifestFileName, out manifestText, problems))
        {
            globalConfigText = string.Empty;
            return false;
        }

        return TryReadPackageFile(packageDir, GlobalConfigFileName, out globalConfigText, problems);
    }

    // The byte budget: a profile file is a globalconfig the guard parses line
    // by line; even a slow reader finishes in a few KiB. One MiB is a hard
    // ceiling that catches a package whose file is junk bytes (or a tarball
    // masquerading as a globalconfig) before `File.ReadAllBytes` allocates a
    // multi-hundred-MiB buffer. The check sits in front of every read so a
    // planted oversized file cannot reach the guard as a body of bytes.
    private const long MaxProfileFileBytes = 1L * 1024 * 1024;

    // The shaped-file check run in front of every read (review 7 of case
    // 0006 step 4 S3g): the file must be a regular file and must fit the
    // one-MiB budget. A directory at this name is refused first - a
    // planted directory would otherwise be classified as "missing"
    // because `FileInfo.Exists` is false for a non-file path. A symlink
    // (`LinkTarget` non-null), a reparse point or device
    // (`FileAttributes.ReparsePoint` / `FileAttributes.Device`) is
    // refused before the bytes are read so a planted file system
    // object cannot influence the overlay. `FileInfo` is the platform-
    // neutral surface: on Linux a `LinkTarget` is set on a symbolic
    // link (the only file-type marker `FileInfo` exposes cross-
    // platform); on Windows it captures symbolic links, junctions and
    // the `ReparsePoint` flag the installer leaves behind. The stat
    // that produces `info` is wrapped by TryStat so the real failure
    // reaches the catch (`new FileInfo` does no IO) and any failure
    // becomes a SY-PROFILE problem naming the file - a planted
    // package cannot tell a denial apart from a corrupted package.
    private static bool RefuseIfNotReadableRegularFile(
        string fileName,
        string path,
        List<ToolProblem> problems)
    {
        // A symlink to a directory is a link, not a directory: Directory.Exists follows it and FileInfo.Exists is
        // false for it, so the link check comes first and names the link.
        if (IsSymbolicLink(path))
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, fileName + ": not a regular file (symbolic link)"));
            return false;
        }

        if (Directory.Exists(path))
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, fileName + ": not a regular file (directory)"));
            return false;
        }

        bool exists = false;
        string? linkTarget = null;
        FileAttributes attrs = default;
        long length = 0;
        if (!TryStat(
            fileName + ": could not be read: ",
            () =>
            {
                FileInfo info = new(path);
                exists = info.Exists;
                if (!exists)
                {
                    return;
                }
                linkTarget = info.LinkTarget;
                attrs = info.Attributes;
                length = info.Length;
            },
            problems))
        {
            return false;
        }

        return RefuseIfNotRegularShape(fileName, exists, linkTarget, attrs, length, problems);
    }

    // True when `path` is a symbolic link (LinkTarget set). A path that cannot be
    // statted counts as no link here; the stat in the caller reports the IO failure.
    private static bool IsSymbolicLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The post-stat shape checks. `exists` is `FileInfo.Exists` (false
    // on a missing file), `linkTarget` is `FileInfo.LinkTarget`
    // (non-null on a symlink), `attrs` is `FileInfo.Attributes`,
    // `length` is `FileInfo.Length`. The first three checks refuse a
    // non-regular shape before the bytes are read; the last refuses
    // the byte-budget overrun.
    private static bool RefuseIfNotRegularShape(
        string fileName,
        bool exists,
        string? linkTarget,
        FileAttributes attrs,
        long length,
        List<ToolProblem> problems)
    {
        if (!exists)
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, fileName + ": file is missing from the restored profile package"));
            return false;
        }

        if (linkTarget is not null)
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, fileName + ": not a regular file (symbolic link)"));
            return false;
        }

        if (attrs.HasFlag(FileAttributes.ReparsePoint) || attrs.HasFlag(FileAttributes.Device))
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, fileName + ": not a regular file (reparse point or device)"));
            return false;
        }

        if (length <= MaxProfileFileBytes)
        {
            return true;
        }

        problems.Add(new ToolProblem(ProfileProblemIds.Profile, fileName + ": file is larger than 1 MiB"));
        return false;
    }

    // One file: bytes once, decoded as strict UTF-8. Missing file, IO
    // failure and invalid UTF-8 are all "ProfileProblemIds.Profile"
    // problems naming the file; the operator fixes the file and re-runs.
    // IO and decoder failures share the message shape so a planted
    // package cannot tell a denial apart from a corrupted package.
    //
    // Bounded read: the shape check (regular file + one-MiB ceiling) lives
    // in `RefuseIfNotReadableRegularFile` and runs before this method's
    // `File.ReadAllBytes` so a planted oversized or non-regular file
    // cannot reach the guard as a body of bytes.
    private static bool TryReadPackageFile(
        string packageDir,
        string fileName,
        out string text,
        List<ToolProblem> problems)
    {
        text = string.Empty;
        string path = Path.Combine(packageDir, fileName);

        if (!RefuseIfNotReadableRegularFile(fileName, path, problems))
        {
            return false;
        }

        byte[]? bytes = null;
        if (!TryStat(
            fileName + ": could not be read: ",
            () => bytes = File.ReadAllBytes(path),
            problems))
        {
            return false;
        }

        try
        {
            text = StrictUtf8.Instance.GetString(bytes!);
            return true;
        }
        catch (DecoderFallbackException ex)
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, fileName + ": invalid UTF-8: " + ex.Message));
            return false;
        }
    }

    // `ProfileManifest.Parse` throws `InvalidDataException` with one
    // human-readable message per refusal; the exception's message is the
    // text the report shows. The path is the file the operator would
    // open, so the refusal names that file. `ProfileManifestVersion.Refusal`
    // returns the message directly (the "older than minimum" / "newer than
    // engine" branches have different text by design, plan item 14). The
    // shape (early-return happy path, refusal as fall-through) keeps the
    // method body flat for RCS1208.
    private static bool TryParseManifestAndVersion(
        string packageDir,
        string manifestText,
        string engineVersion,
        List<ToolProblem> problems)
    {
        string manifestPath = Path.Combine(packageDir, ManifestFileName);

        ProfileManifest manifest;
        try
        {
            manifest = ProfileManifest.Parse(manifestText);
        }
        catch (InvalidDataException ex)
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, manifestPath + ": " + ex.Message));
            return false;
        }

        string? versionRefusal = ProfileManifestVersion.Refusal(manifest, engineVersion);
        if (versionRefusal is null)
        {
            return true;
        }

        problems.Add(new ToolProblem(ProfileProblemIds.Profile, manifestPath + ": " + versionRefusal));
        return false;
    }

    // The policy globalconfig's severity lookup (the EFFECTIVE severity of
    // an id, explicit-then-bulk). `ParsedConfigFile.Explicit` is built with
    // `StringComparer.OrdinalIgnoreCase` (see PolicySeverityLookup.TryParse),
    // so the case-insensitive lookup is the dictionary's contract; the
    // lambda reads it directly. `BulkSeverity` is empty when the file
    // carries no bulk line - returning the empty string would let a
    // profile think the policy sets a rule at "no severity", which the
    // guard treats as a refusal, so the empty bulk falls through to null
    // and the guard refuses the quality rule.
    private static bool TryBuildPolicySeverityOf(
        string policyGlobalConfigPath,
        List<ToolProblem> problems,
        out Func<string, string?>? policySeverityOf)
    {
        policySeverityOf = null;
        PolicySeverityLookup.ParsedConfigFile? parsed = PolicySeverityLookup.TryParse(policyGlobalConfigPath);
        if (parsed is null)
        {
            problems.Add(new ToolProblem(ProfileProblemIds.Profile, "cannot read the policy globalconfig"));
            return false;
        }

        policySeverityOf = id =>
        {
            if (parsed.Explicit.TryGetValue(id, out string? explicitSeverity))
            {
                return explicitSeverity;
            }

            return string.IsNullOrEmpty(parsed.BulkSeverity) ? null : parsed.BulkSeverity;
        };
        return true;
    }

    // The guard's per-line refusal becomes one `ProfileProblemIds.Profile`
    // problem formatted as `<path>:<line>: <message>` so the operator can
    // jump straight to the line. `ProfileGuard.Check` returns one refusal
    // per line (in line order); every refusal is surfaced, no aggregation.
    // A profile with N bad lines gets N problems; the run is exit 2 either
    // way, but a single fix attempt only has to fix one line to make
    // progress.
    private static bool TryCheckProfileGuard(
        string packageDir,
        string globalConfigText,
        Func<string, string?> policySeverityOf,
        List<ToolProblem> problems)
    {
        string globalConfigPath = Path.Combine(packageDir, GlobalConfigFileName);

        IReadOnlyList<ProfileGuardRefusal> refusals = ProfileGuard.Check(
            globalConfigText,
            RuleKinds.Embedded,
            ProfileOptions.Embedded,
            policySeverityOf);

        if (refusals.Count is 0)
        {
            return true;
        }

        foreach (ProfileGuardRefusal refusal in refusals)
        {
            problems.Add(new ToolProblem(
                ProfileProblemIds.Profile,
                globalConfigPath
                    + ":"
                    + refusal.Line.ToString(CultureInfo.InvariantCulture)
                    + ": "
                    + refusal.Message));
        }

        return false;
    }
}