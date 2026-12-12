using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// Resolves the policy closure the inject loads in profile mode (R-023). The
// closure (PolicyClosure) is embedded at lint build time: five packages with
// their exact versions and the SHA-256 of every file the inject will load
// (every file under each third-party package's analyzers/ folder; the six
// Sy11a.Analyzers analyzers/dotnet/cs files; and the buildTransitive folder
// under Sy11a.Analyzers - the globalconfigs, banned lists, props/targets,
// plus the generated Sy11a.Analyzers.Generated.props). This code finds each
// package in the global packages folder, restores whatever is missing (in a
// clean temp project that disables all MSBuild and NuGet parent-directory
// imports and only allows the two trusted sources), then:
//
//   1. refuses any package whose resolved path is not under the trust
//      packages root (SY-TRUST);
//   2. requires the resolved package directory to be exactly
//      "<packages root>/<id lower>/<version>" (no symlink escape),
//      so a foreign or symlinked package directory cannot bypass the
//      hash check (SY-TRUST);
//   3. copies the verified tree (analyzers/**, plus buildTransitive/**
//      for sy11a.analyzers) into <run>/policy/<id>/<version>/ keeping the
//      relative layout. Each copy is read into memory once, the bytes are
//      hashed, and the copy is written from the same bytes;
//   4. marks the copies read-only and the policy directory mode 0700 on
//      Unix. A process running as the same user can change the copies
//      before the compiler reads them; that is outside the gate's
//      threat model (review 2026-10-16);
//   5. hashes the COPIED files against the embedded set; a mismatch, an
//      extra or a missing file is SY-TRUST (a swapped DLL would make
//      profile mode fail open);
//   6. verifies the Microsoft author signature for the two Microsoft-
//      authored packages (VS Threading, BannedApi; SY-TRUST on refusal);
//   7. hands over only the verified file list (never by re-enumerating
//      the directory) - a package with any problem is not handed over.
//
// The original packages-root paths are never handed over. The time-of-
// check/time-of-use gap from a DLL swap is closed by reading the bytes
// once, hashing those bytes, and writing the copy from the same bytes.
//
// A missing package that restore cannot recover is SY-PACKAGES. Exit 2
// follows from the existing problem handling for both codes.
//
// The temp restore project sits in the run directory
// (<run>/sy11a-restore/) and is wiped at the end of the run by the
// ProfileCheck temp-root teardown - no restore artifacts survive the run.
//
// 0006 step 4 S3h: the helpers below (TryRestoreAsync,
// RefuseForeignPackageDir, VerifySourceShape) take an explicit
// `packagesRoot` parameter instead of a TrustRoots. The closure path
// still passes `trust.PackagesRoot`, so the closure's behavior is
// unchanged. The profile path (RestoreIntoAsync + ProfilePackage) is the
// new entry: it restores the profile into a fresh
// <tempRoot>/profile/<id lower>/<version lower>/ and never opens the
// trust packages folder for the profile. The guard only refuses what the
// profile rules forbid; a planted copy in the global folder could carry
// an allowed but unapproved overlay, and only feed provenance prevents
// that (maintainer 2026-10-19).
internal static class InjectPackages
{
    // The packages the inject trusts only through their Microsoft author
    // signature. Meziantou, Roslynator and Sy11a.Analyzers carry no
    // Microsoft signature and are trusted by source and exact pin (R-023).
    private static readonly IReadOnlySet<string> _microsoftAuthoredIds =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "microsoft.visualstudio.threading.analyzers",
            "microsoft.codeanalysis.bannedapianalyzers",
        };

    public static async Task<PolicyResolution> ResolveAsync(
        PolicyClosure closure,
        TrustRoots trust,
        string dotnetPath,
        string runDir,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(closure);
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(dotnetPath);

        List<ResolvedPackage> resolved = [];
        List<ToolProblem> problems = [];

        string restoreDir = Path.Combine(runDir, "sy11a-restore");
        _ = Directory.CreateDirectory(restoreDir);
        string policyRoot = Path.Combine(runDir, "policy");
        CreatePolicyRoot(policyRoot);

        foreach (PolicyPackage package in closure.Packages)
        {
            await TryResolveOneAsync(
                package, closure, trust, dotnetPath, restoreDir, policyRoot, resolved, problems, ct).ConfigureAwait(false);
        }

        return new PolicyResolution(resolved, problems);
    }

    // Resolves one closure package end-to-end. The flow is split across a
    // few helpers (RestoreIfMissing, RefuseForeignPackageDir, ...); this
    // method is the orchestrator. Every step short-circuits on a problem
    // (the package is then skipped) and SY-PACKAGES / SY-TRUST problems are
    // appended to `problems`. The resolved package (or nothing) is added to
    // `resolved` at the very end so the orchestrator never carries state
    // for a package that ultimately failed a check. The packages root the
    // closure path uses is the trust packages root (TrustRoots.PackagesRoot);
    // the profile restore (0006 step 4, S3h) restores into a fresh per-run
    // directory under <tempRoot>/profile/ instead and never reads the trust
    // packages root - the gate's trust in the profile is the sy11a-feed
    // restore, not the bytes the global folder happens to carry.
    private static async Task TryResolveOneAsync(
        PolicyPackage package,
        PolicyClosure closure,
        TrustRoots trust,
        string dotnetPath,
        string restoreDir,
        string policyRoot,
        List<ResolvedPackage> resolved,
        List<ToolProblem> problems,
        CancellationToken ct)
    {
        int problemsAtStart = problems.Count;
        string packagesRoot = trust.PackagesRoot;
        string packageDir = Path.Combine(packagesRoot, package.Id.ToLowerInvariant(), package.Version);
        if (!await RestoreIfMissingAsync(package, packagesRoot, dotnetPath, restoreDir, packageDir, problems, ct).ConfigureAwait(false))
        {
            return;
        }

        if (!RefuseForeignPackageDir(package, packagesRoot, packageDir, problems))
        {
            return;
        }

        // The SOURCE-side shape check (R-023 + defect 2, S3c2): the resolved
        // package directory must be exactly
        // "<packages root>/<id lower>/<version>" with no symlink
        // escape. Per-file trust in profile mode comes from the
        // embedded hash set (VerifyCopiedTree); the copies are
        // checked by hash only. ProfilePackage calls this too
        // (0006 step 4, R-040) - the profile package is restored into
        // the same <packages root>/<id lower>/<version> shape the
        // policy closure uses, so the same gate fits.
        if (!VerifySourceShape(package, packagesRoot, packageDir, problems))
        {
            return;
        }

        string copyRoot = CopyVerifiedTreeFor(package, policyRoot, packageDir);

        // The verification step needs the verified set to hand to T3 (a
        // package with any problem is not handed over - review 5
        // finding 5). When verification fails the problem count rises
        // and the build is skipped; on success, the verified set is the
        // exact list of files T3 will load.
        if (!VerifyCopiedTree(package, closure, packageDir, copyRoot, problems, out Dictionary<string, string> verifiedAnalyzers, out Dictionary<string, string> verifiedBuildTransitive))
        {
            AddDevelopmentBuildHint(package, problems, problemsAtStart, WorkspaceEngine.VersionOf(typeof(InjectPackages).Assembly));
            return;
        }

        await VerifyMicrosoftSignatureAsync(package, trust, dotnetPath, problems, ct).ConfigureAwait(false);

        // Per review 5: a package with any problem is not handed over.
        // The signature step ran last; a SY-TRUST here means T3 cannot
        // trust the package, so the resolved list stays empty for it.
        if (problems.Count > problemsAtStart)
        {
            return;
        }

        resolved.Add(BuildResolvedPackage(package, copyRoot, verifiedAnalyzers, verifiedBuildTransitive));
    }

    // issue #449: in profile mode a hash mismatch on Sy11a.Analyzers at the
    // running tool's own version almost always means the user ran
    // `dotnet run --project src/Sy11a.Lint` from a fresh tree (the embedded
    // closure pins the tree's DLLs; the NuGet cache holds the released
    // package of the same version). Profile mode never trusts the tree; the
    // user runs the released tool or points NUGET_PACKAGES at a private
    // packages folder that holds the tree's own pack. Attached only when at
    // least one new problem ends with ": hash mismatch" so unrelated
    // SY-TRUST failures do not get the same advice.
    internal static void AddDevelopmentBuildHint(PolicyPackage package, List<ToolProblem> problems, int problemsAtStart, string toolVersion)
    {
        if (!string.Equals(package.Id, "Sy11a.Analyzers", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(package.Version, toolVersion, StringComparison.Ordinal))
        {
            return;
        }

        bool hashMismatch = false;
        for (int i = problemsAtStart; i < problems.Count; i++)
        {
            if (problems[i].Message.EndsWith(": hash mismatch", StringComparison.Ordinal))
            {
                hashMismatch = true;
                break;
            }
        }

        if (!hashMismatch)
        {
            return;
        }

        problems.Add(new ToolProblem("SY-TRUST",
            $"{package.Id} {package.Version}: this sy11a-lint is a development build: its embedded policy closure matches only the Sy11a.Analyzers package packed from the same tree, not the {package.Version} package in the NuGet cache. Profile mode never trusts the tree. Run the released tool (dotnet tool install Sy11a.Lint --version {package.Version} --tool-path <dir>), or point NUGET_PACKAGES at a private packages folder that holds the tree's own pack (docs/reference/profile-mode-development.md)"));
    }

    // Restores the missing package into the named packages root. Returns
    // false on a restore failure (the problem is already in `problems`).
    // The package dir is created on disk by the restore and is the next
    // step's working directory. The closure path passes
    // `packagesRoot = trust.PackagesRoot`; the profile path (0006 step 4,
    // S3h) passes the per-run temp packages root and uses RestoreIntoAsync
    // (no exists-skip) instead of this entry, so a planted copy of the
    // profile in the trust packages folder can never reach the overlay.
    private static async Task<bool> RestoreIfMissingAsync(
        PolicyPackage package,
        string packagesRoot,
        string dotnetPath,
        string restoreDir,
        string packageDir,
        List<ToolProblem> problems,
        CancellationToken ct)
    {
        if (Directory.Exists(packageDir))
        {
            return true;
        }

        string? sy11aKey = await FindSy11aSourceKeyAsync(dotnetPath, ct).ConfigureAwait(false);
        if (sy11aKey is null)
        {
            problems.Add(new ToolProblem("SY-PACKAGES",
                $"{package.Id} {package.Version}: refused: source key for {TrustedSources.Sy11aGitHubUrl} is reserved by the temp restore nuget.config (e.g. 'nuget.org'); a wrong restore would fail open, refusing to choose it"));
            return false;
        }

        string? error = await TryRestoreAsync(
            package, packagesRoot, dotnetPath, restoreDir, sy11aKey, sy11aFeedPackageId: null, isolateCaches: false, ct).ConfigureAwait(false);
        if (error is not null)
        {
            problems.Add(new ToolProblem("SY-PACKAGES", $"{package.Id} {package.Version}: {error}"));
            return false;
        }

        if (Directory.Exists(packageDir))
        {
            return true;
        }

        problems.Add(new ToolProblem("SY-PACKAGES",
            $"{package.Id} {package.Version}: restore produced no package directory at {packageDir}"));
        return false;
    }

    // Restores the package into the named packages root with NO exists-skip
    // (0006 step 4, S3h): the profile package is restored from the sy11a
    // feed into a fresh <tempRoot>/profile/<id lower>/<version lower>/ on
    // every run, never read from the shared global packages folder. The
    // guard only refuses what the profile rules forbid; a planted copy in
    // the global folder could carry an allowed but unapproved overlay, and
    // only feed provenance prevents that (maintainer 2026-10-19). Returns
    // an error message on failure (or null on success) so the caller can
    // route the message into its own problem list - the closure path
    // routes the same shape through SY-PACKAGES, the profile path does the
    // same. The sy11a-key lookup and the SY-PACKAGES refusal for a
    // reserved key are the same as RestoreIfMissingAsync; the restore
    // itself reuses TryRestoreAsync (now parameterized on packagesRoot).
    // The exists-skip on the trust packages folder is the entire reason
    // this entry exists - RestoreIfMissingAsync would happily hand back a
    // planted foreign copy because the dir is already on disk.
    internal static async Task<string?> RestoreIntoAsync(
        PolicyPackage package,
        string packagesRoot,
        string dotnetPath,
        string restoreDir,
        string? sy11aFeedPackageId,
        CancellationToken ct)
    {
        string? sy11aKey = await FindSy11aSourceKeyAsync(dotnetPath, ct).ConfigureAwait(false);
        if (sy11aKey is null)
        {
            return $"{package.Id} {package.Version}: refused: source key for {TrustedSources.Sy11aGitHubUrl} is reserved by the temp restore nuget.config (e.g. 'nuget.org'); a wrong restore would fail open, refusing to choose it";
        }

        return await TryRestoreAsync(
            package, packagesRoot, dotnetPath, restoreDir, sy11aKey, sy11aFeedPackageId, isolateCaches: true, ct).ConfigureAwait(false);
    }

    // Refuse (SY-TRUST) a resolved package dir outside the named packages
    // root, the same path-trust rule PackageLocation uses for analyzer
    // paths: a symlinked or otherwise redirected package directory would
    // otherwise let the agent's writable disk pass the hash check on
    // foreign bytes. The closure path passes `packagesRoot =
    // trust.PackagesRoot`; the profile path (0006 step 4, S3h) passes the
    // per-run temp packages root - the gate's trust in the profile is the
    // feed provenance of that per-run restore, not the bytes the trust
    // packages folder happens to carry.
    internal static bool RefuseForeignPackageDir(
        PolicyPackage package,
        string packagesRoot,
        string packageDir,
        List<ToolProblem> problems)
    {
        string? resolvedRoot = PathHelper.ResolveFinal(packagesRoot);
        string? resolvedPackageDir = PathHelper.ResolveFinal(packageDir);
        // #1221: strictly under the root (the root itself is no package directory); not
        // widened to IsAtOrUnder. Both paths reach the message through Neutralise: a
        // directory name can carry a line break or a backtick.
        if (!string.IsNullOrEmpty(resolvedRoot)
            && !string.IsNullOrEmpty(resolvedPackageDir)
            && TrustRoots.IsStrictlyUnder(resolvedPackageDir, resolvedRoot))
        {
            return true;
        }

        string shownDir = resolvedPackageDir is null ? "<unresolvable>" : UntrustedSpellingNote.Neutralise(resolvedPackageDir);
        string shownRoot = resolvedRoot is null ? "<unresolvable>" : UntrustedSpellingNote.Neutralise(resolvedRoot);
        problems.Add(new ToolProblem("SY-TRUST",
            $"{package.Id} {package.Version}: package directory {shownDir} is not under the trust packages root {shownRoot}"));
        return false;
    }

    // The source-side pinned-shape check (R-023 + defect 2, S3c2). The
    // resolved package directory must be exactly
    // "<packages root>/<id lower>/<version>" inside the packages root,
    // with no symlink escape. Per-file trust in profile mode comes
    // from the exact hash set (every entry in the closure hashes a
    // particular file under <packageDir>/analyzers/... or
    // <packageDir>/buildTransitive/...) - a file the closure does
    // not name is reported by VerifyCopiedTree as "not in the
    // embedded set", and a file whose hash disagrees is reported
    // as "hash mismatch". The earlier per-file
    // PackageLocation.IsTrustedAnalyzerPath check (review 2 finding
    // 2) was applied to every .dll under analyzers/ - including
    // *.resources.dll satellites and the analyzers/cs, analyzers/vb
    // layouts the real VS Threading and BannedApi packages ship -
    // and rejected those packages even though every byte hashes
    // correctly. PackageLocation is unchanged and remains the gate
    // SY-ANALYZER uses for --full.
    //
    // The check is exposed to ProfilePackage (0006 step 4, R-040, S3c2,
    // S3h): the profile package is restored through the same
    // InjectPackages path into <packages root>/<id lower>/<version>,
    // where `packagesRoot` is the per-run temp packages root
    // (<tempRoot>/profile/), so the same shape gate fits (same
    // <root>/<id lower>/<version> layout). A problem here is appended as a
    // ToolProblem with SY-TRUST id and the package id / version the
    // caller passed; ProfilePackage re-stamps the appended problem to
    // ProfileProblemIds.Profile for the profile-report code path.
    internal static bool VerifySourceShape(
        PolicyPackage package,
        string packagesRoot,
        string packageDir,
        List<ToolProblem> problems)
    {
        if (PathHelper.ResolveFinal(packagesRoot) is not { Length: > 0 } resolvedRoot
            || PathHelper.ResolveFinal(packageDir) is not { Length: > 0 } resolvedPackageDir)
        {
            problems.Add(new ToolProblem("SY-TRUST",
                $"{package.Id} {package.Version}: could not resolve package directory {UntrustedSpellingNote.Neutralise(packageDir)} against the trust packages root {UntrustedSpellingNote.Neutralise(packagesRoot)}"));
            return false;
        }

        string expected = Path.Combine(resolvedRoot, package.Id.ToLowerInvariant(), package.Version);
        if (PathHelper.PathsEqual(resolvedPackageDir, expected))
        {
            return true;
        }

        problems.Add(new ToolProblem("SY-TRUST",
            $"{package.Id} {package.Version}: package directory {UntrustedSpellingNote.Neutralise(resolvedPackageDir)} is not the pinned location {UntrustedSpellingNote.Neutralise(expected)} inside the trust packages root {UntrustedSpellingNote.Neutralise(resolvedRoot)}"));
        return false;
    }

    private static async Task VerifyMicrosoftSignatureAsync(
        PolicyPackage package,
        TrustRoots trust,
        string dotnetPath,
        List<ToolProblem> problems,
        CancellationToken ct)
    {
        if (!_microsoftAuthoredIds.Contains(package.Id))
        {
            return;
        }

        string? signatureError = await VerifyAuthorSignatureAsync(
            package, trust, dotnetPath, ct).ConfigureAwait(false);
        if (signatureError is null)
        {
            return;
        }

        problems.Add(new ToolProblem("SY-TRUST",
            $"{package.Id} {package.Version}: {signatureError}"));
    }

    // Compute the policy-copy directory path. The actual copy + hash
    // step runs in CopyAndHashSubtree (called from VerifyCopiedTree),
    // which reads each source file once, hashes the bytes, and writes
    // the copy from the same bytes. Keeping the path computation here
    // means VerifyCopiedTree can call CopyAndHashSubtree with both the
    // source dir and the copy root without recomputing either.
    private static string CopyVerifiedTreeFor(PolicyPackage package, string policyRoot, string packageDir)
        => Path.Combine(policyRoot, package.Id.ToLowerInvariant(), Path.GetFileName(packageDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));

    // Runs the hash verification over the policy copy. On any mismatch
    // the package is skipped (T3 cannot trust it); the problems are
    // appended and the caller adds nothing to `resolved`. The verified
    // file list is the source of truth T3 receives (per review 5): a
    // package with any problem is not handed over. The verified
    // dictionaries (per-tag, only the entries whose hash matches) are
    // returned alongside the bool so BuildResolvedPackage can use them
    // directly - it does NOT re-enumerate the directory.
    private static bool VerifyCopiedTree(
        PolicyPackage package,
        PolicyClosure closure,
        string packageDir,
        string copyRoot,
        List<ToolProblem> problems,
        out Dictionary<string, string> verifiedAnalyzers,
        out Dictionary<string, string> verifiedBuildTransitive)
    {
        // Per-package isolation (defect 3): the shared `problems` list
        // may already carry SY-PACKAGES / SY-TRUST problems for an
        // earlier package. The return value of this method reflects
        // whether the *current* package produced any new problems,
        // measured against the count at the start of this method -
        // never against an absolute zero. That way a failing earlier
        // package neither marks this package bad (false negative) nor
        // swallows this package's own SY-TRUST (false positive).
        int problemsAtStart = problems.Count;

        Dictionary<string, string> copiedAnalyzers = CopyAndHashSubtree(
            package, packageDir, copyRoot, "analyzers", problems);

        verifiedAnalyzers = FilterMatches(package, closure.ExpectedHashes, copiedAnalyzers, "dll", problems);

        if (!string.Equals(package.Id, "sy11a.analyzers", StringComparison.OrdinalIgnoreCase))
        {
            verifiedBuildTransitive = [with(StringComparer.Ordinal)];
            return problems.Count == problemsAtStart;
        }

        string sourceBuildTransitive = Path.Combine(packageDir, "buildTransitive");
        if (!Directory.Exists(sourceBuildTransitive))
        {
            verifiedBuildTransitive = [with(StringComparer.Ordinal)];
            problems.Add(new ToolProblem("SY-TRUST",
                $"{package.Id} {package.Version}: buildTransitive directory not found at {sourceBuildTransitive}"));
            return false;
        }

        Dictionary<string, string> copiedBuildTransitive = CopyAndHashSubtree(
            package, packageDir, copyRoot, "buildTransitive", problems);

        verifiedBuildTransitive = FilterMatches(package, closure.ExpectedHashes, copiedBuildTransitive, "file", problems);
        return problems.Count == problemsAtStart;
    }

    // The two-way comparison (review 4) plus a return of the verified set
    // (the on-disk entries whose hash matches the embedded set). Each
    // mismatch is reported as a SY-TRUST; the function returns the
    // entries that did match, which is what T3 will load. The keys are
    // "<tag> <id> <path>".
    private static Dictionary<string, string> FilterMatches(
        PolicyPackage package,
        IReadOnlyDictionary<string, string> expected,
        Dictionary<string, string> onDisk,
        string tag,
        List<ToolProblem> problems)
    {
        Dictionary<string, string> verified = [with(StringComparer.Ordinal)];
        HashSet<string> expectedKeys = CollectExpectedKeys(package, expected, tag);

        foreach (string key in expectedKeys)
        {
            string filePath = KeyRelativePath(key);
            if (!onDisk.TryGetValue(key, out string? hash))
            {
                problems.Add(new ToolProblem("SY-TRUST",
                    $"{package.Id} {package.Version}: {filePath}: missing on disk"));
                continue;
            }
            if (!expected.TryGetValue(key, out string? expectedHash)
                || !string.Equals(expectedHash, hash, StringComparison.Ordinal))
            {
                problems.Add(new ToolProblem("SY-TRUST",
                    $"{package.Id} {package.Version}: {filePath}: hash mismatch"));
                continue;
            }

            _ = verified.TryAdd(key, hash);
        }

        foreach (string key in onDisk.Keys)
        {
            if (!expectedKeys.Contains(key))
            {
                string filePath = KeyRelativePath(key);
                problems.Add(new ToolProblem("SY-TRUST",
                    $"{package.Id} {package.Version}: {UntrustedSpellingNote.Neutralise(filePath)}: not in the embedded set"));
            }
        }

        return verified;
    }

    // Build ResolvedPackage from the verified set (review 5 + review 3 nit):
    // the file lists come from the dictionaries VerifyCopiedTree produced,
    // not from a fresh Directory.EnumerateFiles on the copy. The keys
    // ("<tag> <id> <path>") carry the package-relative path; the full
    // path on disk is "<copyRoot>/<path>". The buildTransitive list is
    // the exact verified file list (review 3 nit) - handing over the
    // directory would let a future change to the copy layout silently
    // widen the set the inject loads.
    private static ResolvedPackage BuildResolvedPackage(
        PolicyPackage package,
        string copyRoot,
        Dictionary<string, string> verifiedAnalyzers,
        Dictionary<string, string> verifiedBuildTransitive)
    {
        return new ResolvedPackage(package, copyRoot,
            CopiedPaths(verifiedBuildTransitive, copyRoot), CopiedPaths(verifiedAnalyzers, copyRoot));
    }

    // The verified set's keys are the "<tag> <id> <path>" keys; the copy's full
    // paths are "<copyRoot>/<path>".
    private static List<string> CopiedPaths(Dictionary<string, string> verified, string copyRoot)
    {
        List<string> paths = [];
        foreach (string key in verified.Keys)
        {
            string relative = KeyRelativePath(key);
            paths.Add(Path.Combine(copyRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        }

        return paths;
    }

    // The signature-verification step for the Microsoft-authored packages
    // (VS Threading, BannedApi). Returns the refusal reason on a non-empty
    // string, null on a valid Microsoft author signature. Uses
    // PackageSignatureTrust's internal `EvaluatePackageAsync` so the verify
    // and p7s-decoding stay in one place (R-023 + track D 2026-10-16); the
    // global packages folder is writable under the gate, so the dll
    // byte-identity check is the build-time SHA-256 comparison done in
    // CopyAndHashSubtree, not the per-run check this method used to do.
    // The caller's CancellationToken is threaded through: a long p7s
    // decode or a slow verify can now be cancelled from the run's
    // cancellation source, and a cancelled verify surfaces as an
    // OperationCanceledException up to ProfileCheck's OCE handler.
    // The verification answers to the config the gate wrote and to nothing
    // above the working root (#1064); a verification that could not run is
    // the gate's failure and lands in the same SY-TRUST problem as a
    // refusal.
    private static async Task<string?> VerifyAuthorSignatureAsync(
        PolicyPackage package,
        TrustRoots trust,
        string dotnetPath,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // The gate's own private root (#1064): a fresh directory under the user's
        // cache root or runtime directory, writable by the gate's user alone. A
        // home that cannot give one falls back to the run's own private tree (the
        // trust roots carry it) - allowed only because the verify names its own
        // config.
        // The refusal names the directory at fault and the fix.
        (string? workingDirectory, string? refusal) = GateNuGetConfig.CreatePrivateRoot("nuget-verify", trust.RepositoryRoot,
            runTempRootOfACommandThatNamesItsOwnConfig: trust.RunTempRoot);
        if (workingDirectory is null)
        {
            return $"the gate could not own a private directory for the signature verification: {refusal}";
        }

        try
        {
            PackageSignatureTrust.PackageVerdict verdict = await PackageSignatureTrust.EvaluatePackageAsync(
                trust, dotnetPath, workingDirectory, package.Id, package.Version, ct).ConfigureAwait(false);
            return verdict.Reason;
        }
        finally
        {
            try { Directory.Delete(workingDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // The combined copy + hash step (review 4 finding 4, review 5 finding
    // 5, review 6). Each source file is read into memory once, the bytes
    // are hashed, the copy is written from the same bytes (so the
    // time-of-check/time-of-use gap is closed), and the copy is marked
    // read-only. The resulting dictionary's keys are the
    // "<tag> <id> <path>" keys the embedded set uses.
    private static Dictionary<string, string> CopyAndHashSubtree(
        PolicyPackage package,
        string packageDir,
        string copyRoot,
        string subDir,
        List<ToolProblem> problems)
    {
        Dictionary<string, string> result = [with(StringComparer.Ordinal)];
        string sourceRoot = Path.Combine(packageDir, subDir);
        string copySubRoot = Path.Combine(copyRoot, subDir);
        if (!Directory.Exists(sourceRoot))
        {
            return result;
        }

        IEnumerable<string> sourceFiles;
        try
        {
            sourceFiles = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories);
        }
        catch (IOException ex)
        {
            problems.Add(EnumerateFailure(package, subDir, ex));
            return result;
        }
        catch (UnauthorizedAccessException ex)
        {
            problems.Add(EnumerateFailure(package, subDir, ex));
            return result;
        }

        foreach (string sourcePath in sourceFiles)
        {
            (string Key, string Hash)? entry = CopyAndHashOneFile(package, sourceRoot, copySubRoot, subDir, sourcePath, problems);
            if (entry is not null)
            {
                _ = result.TryAdd(entry.Value.Key, entry.Value.Hash);
            }
        }

        return result;
    }

    private static ToolProblem EnumerateFailure(PolicyPackage package, string subDir, Exception ex)
        => new("SY-TRUST", $"{package.Id} {package.Version}: could not enumerate {subDir}: {ex.Message}");

    // The per-file copy + hash + read-only step (review 6). Returns the
    // (key, hash) pair for the verified set on success, or null on any
    // problem (a SY-TRUST is appended to `problems`). The read happens
    // BEFORE the hash and the write use the same bytes, so the
    // time-of-check/time-of-use gap is closed: a swap of the source
    // file between hash and write would still match the embedded set,
    // but the runtime's later comparison uses the same bytes the
    // runtime's compiler reads. The residual at the copy step: a
    // process running as the same user can change the copies before
    // the compiler reads them; that is outside the gate's threat
    // model (review 2026-10-16).
    private static (string Key, string Hash)? CopyAndHashOneFile(
        PolicyPackage package,
        string sourceRoot,
        string copySubRoot,
        string subDir,
        string sourcePath,
        List<ToolProblem> problems)
    {
        string relative = Path.GetRelativePath(sourceRoot, sourcePath).Replace('\\', '/');
        string targetPath = Path.Combine(copySubRoot, relative.Replace('/', Path.DirectorySeparatorChar));

        if (!EnsureTargetDir(package, targetPath, problems))
        {
            return null;
        }

        byte[]? bytes = ReadAllBytes(package, sourcePath, relative, problems);
        if (bytes is null)
        {
            return null;
        }

        string hash = InjectFileWriter.Sha256Hex(bytes);
        if (!WriteAllBytes(package, targetPath, relative, bytes, problems))
        {
            return null;
        }

        MarkReadOnly(targetPath);

        string tag = string.Equals(subDir, "analyzers", StringComparison.Ordinal) ? "dll" : "file";
        return ($"{tag} {package.Id} {subDir}/{relative}", hash);
    }

    private static bool EnsureTargetDir(PolicyPackage package, string targetPath, List<ToolProblem> problems)
    {
        string? targetDir = Path.GetDirectoryName(targetPath);
        if (string.IsNullOrEmpty(targetDir))
        {
            return true;
        }

        return TryIo(package, $"could not create {targetDir}", () => Directory.CreateDirectory(targetDir), problems);
    }

    private static byte[]? ReadAllBytes(PolicyPackage package, string sourcePath, string relative, List<ToolProblem> problems)
    {
        try
        {
            return File.ReadAllBytes(sourcePath);
        }
        catch (IOException ex)
        {
            problems.Add(new ToolProblem("SY-TRUST",
                $"{package.Id} {package.Version}: could not read {relative}: {ex.Message}"));
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            problems.Add(new ToolProblem("SY-TRUST",
                $"{package.Id} {package.Version}: could not read {relative}: {ex.Message}"));
            return null;
        }
    }

    private static bool WriteAllBytes(PolicyPackage package, string targetPath, string relative, byte[] bytes, List<ToolProblem> problems)
        => TryIo(package, $"could not write {relative}", () => File.WriteAllBytes(targetPath, bytes), problems);

    // Every copy-step IO failure reports the same SY-TRUST problem:
    // "<id> <version>: could not <what>: <os message>". The IOException and
    // UnauthorizedAccessException handlers are the whole difference between
    // the create/write helpers, so they live here once.
    private static bool TryIo(PolicyPackage package, string problem, Action action, List<ToolProblem> problems)
    {
        try
        {
            action();
            return true;
        }
        catch (IOException ex)
        {
            problems.Add(new ToolProblem("SY-TRUST",
                $"{package.Id} {package.Version}: {problem}: {ex.Message}"));
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            problems.Add(new ToolProblem("SY-TRUST",
                $"{package.Id} {package.Version}: {problem}: {ex.Message}"));
            return false;
        }
    }

    // Mark the copy read-only on every OS. The UnixFileMode call is
    // guarded by an OS check so CA1416 is satisfied cross-platform;
    // FileAttributes.ReadOnly covers Windows. The combination is the
    // closest a cross-platform .NET 10 API can get. The residual at
    // the copy step: a process running as the same user can change
    // the copies before the compiler reads them; that is outside the
    // gate's threat model (review 2026-10-16).
    private static void MarkReadOnly(string targetPath)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            try
            {
                File.SetUnixFileMode(targetPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.SetUnixFileMode(targetPath, UnixFileMode.UserRead);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (NotSupportedException) { }
        }

        try
        {
            File.SetAttributes(targetPath, FileAttributes.ReadOnly);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (NotSupportedException) { }
    }

    // Selects the embedded keys for a package that match a given tag prefix
    // ("dll" for analyzer files, "file" for buildTransitive files). The
    // embedded key has the form "<tag> <id> <package-relative path>"; the
    // hash is the value, not part of the key.
    private static HashSet<string> CollectExpectedKeys(
        PolicyPackage package, IReadOnlyDictionary<string, string> expected, string tag)
    {
        HashSet<string> expectedKeys = [with(StringComparer.Ordinal)];
        foreach (string key in expected.Keys)
        {
            string[] parts = key.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not 3)
            {
                continue;
            }

            if (!string.Equals(parts[0], tag, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.Equals(parts[1], package.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            _ = expectedKeys.Add(key);
        }

        return expectedKeys;
    }

    // Returns the path portion of a "<tag> <id> <path>" key (the third
    // space-separated field). The path may itself contain '/'
    // (subdirectories) but never a space. The hash is the dictionary
    // value, not part of the key.
    private static string KeyRelativePath(string key)
    {
        string[] parts = key.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length is 3 ? parts[2] : key;
    }

    // The policy directory is created mode 0700 on Unix so a same-user
    // process cannot list or read the files the inject will load. A
    // process running as the same user can still change the copies
    // before the compiler reads them; that is outside the gate's
    // threat model (review 2026-10-16). The byte-hash step
    // catches a swap that the OS allows.
    private static void CreatePolicyRoot(string policyRoot)
    {
        if (!Directory.Exists(policyRoot))
        {
            _ = Directory.CreateDirectory(policyRoot);
        }

        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        TrySetPolicyRootUnixMode(policyRoot);
    }

    // Self-guarded with the same OS check so the File.SetUnixFileMode
    // call site is only reachable on Linux/macOS, satisfying CA1416.
    private static void TrySetPolicyRootUnixMode(string policyRoot)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(policyRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (NotSupportedException) { }
    }

    // Restores the missing package into the named packages root through a
    // temp SDK project in the run directory. The project lists the missing
    // package as a PackageDownload; the nuget.config it sits next to clears
    // every inheritable section it relies on and re-adds the two trusted
    // sources with the sy11a-feed name the user's configuration gave that
    // URL (or the fallback "sy11a" key). packageSourceMapping routes
    // sy11a.analyzers to the sy11a feed and every other id to nuget.org.
    //
    // The restore is launched with
    //   -p:ImportDirectoryBuildProps=false
    //   -p:ImportDirectoryBuildTargets=false
    //   -p:ImportDirectoryPackagesProps=false
    //   -p:RestorePackagesPath=<packagesRoot>
    //   -noAutoResponse
    //   -nodeReuse:false
    // The three ImportDirectory* switches ignore any
    // Directory.Build.props/.targets/Directory.Packages.props above the
    // run directory (a consumer could otherwise plant one in /tmp to
    // steer the restore - code execution in the trusted dotnet).
    // -noAutoResponse ignores any Directory.Build.rsp in /tmp or above
    // (a response file can carry -logger:<dll>, which is code execution).
    // -nodeReuse:false stops MSBuild from re-using a long-lived node
    // whose state from a previous, less-trusted run could affect this
    // one. The child dotnet runs through the shared BuildProcess
    // runner: the trust allowlist (HOME, NUGET_PACKAGES, ...), the
    // caller's CancellationToken, the 2-minute timeout. The source-key
    // lookup runs in the user's home directory (not the run directory),
    // so a planted /tmp/NuGet.Config cannot name the sy11a URL under a
    // key the user's credentials also live under; the bytes the restore
    // pulls are hash-checked afterwards, so the impact is limited to
    // which key the user's credentials are matched under.
    //
    // 0006 step 4 S3h: `packagesRoot` is now a parameter. The closure path
    // passes `trust.PackagesRoot`; the profile path passes the per-run
    // temp packages root (<tempRoot>/profile/), so the profile restore
    // can land in a fresh directory the trust packages folder never
    // touches.
    //
    // 0006 step 4 S3i: `isolateCaches` is a per-call switch the profile
    // path passes true and the closure path passes false. With it set,
    // the restore lands in a per-run NUGET_HTTP_CACHE_PATH / NUGET_PLUGINS_CACHE_PATH
    // built under `restoreDir`, and two extra switches (RestoreNoHttpCache
    // and RestoreForce) are appended to the argument list. The reason is
    // feed provenance (maintainer 2026-10-19): the shared HTTP cache
    // under the user's home is writable by the agent, so a .nupkg the
    // restore reads from it would not be the bytes the sy11a feed
    // served, which would silently defeat the fresh-folder story the
    // profile restore is built around. The temp restore nuget.config
    // already clears fallbackPackageFolders, so the per-run packages
    // folder never inherits a parent globalPackagesFolder either; the
    // HTTP cache is the last shared cache the restore can still see.
    private static async Task<string?> TryRestoreAsync(
        PolicyPackage package,
        string packagesRoot,
        string dotnetPath,
        string restoreDir,
        string sy11aKey,
        string? sy11aFeedPackageId,
        bool isolateCaches,
        CancellationToken ct)
    {
        // Single-package restore is rare in production (the run directory is
        // wiped per run; the solution's own restore pulls the four third-party
        // packages and Sy11a.Analyzers carries them transitively). When it
        // does happen we still want a one-shot restore that brings in just
        // this package.
        string projectDir = Path.Combine(restoreDir, "sy11a-restore-" + Guid.NewGuid().ToString("N"));
        // Fail closed on a packages root that cannot be resolved (a link
        // cycle, a chain of more than 40 links, or access denied on a
        // link): the restore must pin the resolved root, not an
        // unresolved spelling a link chain could redirect.
        if (PathHelper.ResolveFinal(packagesRoot) is not { } resolvedPackagesRoot)
        {
            return $"refused: the packages root {packagesRoot} cannot be resolved ({PathHelper.UnresolvableReason})";
        }

        _ = Directory.CreateDirectory(projectDir);
        try
        {
            WriteRestoreProject(projectDir, package);
            WriteRestoreNuGetConfig(projectDir, sy11aKey, sy11aFeedPackageId);

            IReadOnlyList<KeyValuePair<string, string>>? environment = BuildRestoreEnvironment(restoreDir, isolateCaches);

            string[] arguments = BuildRestoreArguments(projectDir, resolvedPackagesRoot, isolateCaches);
            BuildProcessResult result = await BuildProcess.RunAsync(
                dotnetPath,
                arguments,
                projectDir,
                environment,
                sandbox: null,
                ct).ConfigureAwait(false);

            if (result.ExitCode is not 0)
            {
                return $"restore failed: {FormatRestoreFailure(result.Output)}";
            }

            return null;
        }
        finally
        {
            try { Directory.Delete(projectDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // The environment for the child restore: per-run NuGet caches when
    // `isolateCaches` is set, null otherwise.
    //
    // 0006 step 4 S3i: when `isolateCaches` is set, point the
    // shared NuGet caches at fresh directories under `restoreDir`
    // (the run's temp root). The directories are created here so
    // the env the child sees names paths that already exist; a
    // missing parent would still let NuGet fall back to the
    // home-default location for some operations. The closures
    // (BuildProcess) tear down the run directory on exit, so the
    // fresh caches never escape a single run.
    private static IReadOnlyList<KeyValuePair<string, string>>? BuildRestoreEnvironment(
        string restoreDir,
        bool isolateCaches)
    {
        if (!isolateCaches)
        {
            return null;
        }

        string httpCachePath = Path.Combine(restoreDir, "nuget-http-cache");
        string pluginsCachePath = Path.Combine(restoreDir, "nuget-plugins-cache");
        _ = Directory.CreateDirectory(httpCachePath);
        _ = Directory.CreateDirectory(pluginsCachePath);
        return
        [
            new KeyValuePair<string, string>("NUGET_HTTP_CACHE_PATH", httpCachePath),
            new KeyValuePair<string, string>("NUGET_PLUGINS_CACHE_PATH", pluginsCachePath),
        ];
    }

    // The argument list for the single-package restore. Every switch
    // here has a security reason documented inline. `isolateCaches`
    // (0006 step 4 S3i) is set only by the profile restore path; when
    // it is true, two extra switches are appended that tell MSBuild /
    // NuGet to bypass the shared HTTP cache and re-resolve every
    // package even if a cached copy exists - belt and braces with the
    // NUGET_HTTP_CACHE_PATH / NUGET_PLUGINS_CACHE_PATH environment the
    // caller also sets.
    private static string[] BuildRestoreArguments(string projectDir, string resolvedPackagesRoot, bool isolateCaches)
    {
        string projectPath = Path.Combine(projectDir, "sy11a-restore.csproj");
        // 0006 step 4 S3i: skip the shared HTTP cache and re-
        // resolve every package even when a cached copy exists.
        // Feed provenance (maintainer 2026-10-19): the shared
        // HTTP cache under the user's home is writable by the
        // agent, so a .nupkg served from it is not necessarily
        // the bytes the configured feeds served. Together with the
        // NUGET_HTTP_CACHE_PATH redirect the caller sets, these
        // two switches guarantee the restore reads no .nupkg that
        // was not downloaded into this run's per-run cache.
        string[] isolateCachesSwitches = isolateCaches
            ? ["-p:RestoreNoHttpCache=true", "-p:RestoreForce=true"]
            : [];
        string[] arguments =
        [
            "restore",
            projectPath,
            // Disable every parent-directory MSBuild and NuGet file
            // import: the run dir is under the system temp folder, and a
            // consumer could plant a Directory.Build.props/.targets
            // there to steer the restore (code execution in the trusted
            // dotnet). These three ImportDirectory* switches block that;
            // the per-project file still runs the restore, just without
            // any inherited metadata.
            "-p:ImportDirectoryBuildProps=false",
            "-p:ImportDirectoryBuildTargets=false",
            "-p:ImportDirectoryPackagesProps=false",
            // Pin the packages folder: the restore would otherwise
            // honour NUGET_PACKAGES or the user's nuget.config
            // globalPackagesFolder. For the closure path this is the
            // trust packages root, so the dll paths match what the
            // resolver will scan next. For the profile path (S3h) it
            // is the per-run temp packages root (<tempRoot>/profile/),
            // so the restore lands in the fresh folder the writer then
            // drops the overlay into.
            "-p:RestorePackagesPath=" + resolvedPackagesRoot,
            // Ignore a Directory.Build.rsp in /tmp or above (a
            // response file can carry -logger:<dll>, which is code
            // execution in the trusted dotnet).
            "-noAutoResponse",
            // Do not reuse a long-lived MSBuild node; a previous,
            // less-trusted run's state could affect this one.
            "-nodeReuse:false",
            .. isolateCachesSwitches,
        ];
        return arguments;
    }

    private static void WriteRestoreProject(string projectDir, PolicyPackage package)
    {
        // S3c2: the project XML is built with XElement / XAttribute in
        // RestoreProjectWriter (src/Sy11a.Lint/Report/RestoreProjectWriter.cs),
        // not string interpolation - so a crafted package id or version
        // cannot escape an attribute and inject MSBuild XML into the
        // project the trusted dotnet runs. The Cli.Profile layer
        // cannot import System.Xml.Linq (architecture.yaml tool-layering
        // rule), so the XML construction lives in the Report layer
        // next to NuGetConfigWriter. The produced file is the same
        // shape `Directory.Packages.props` uses: `Sdk="Microsoft.NET.Sdk"`,
        // TargetFramework=net11.0, and one `<PackageDownload Include="..."
        // Version="[version]" />` line.
        RestoreProjectWriter.Write(projectDir, package.Id, package.Version);
    }

    private static void WriteRestoreNuGetConfig(string projectDir, string sy11aKey, string? sy11aFeedPackageId)
        => NuGetConfigWriter.Write(projectDir, sy11aKey, sy11aFeedPackageId);

    // The sy11a-feed key in the user's NuGet configuration, so the temp
    // project's nuget.config can match it (R-090: credentials are matched by
    // source key). Runs `dotnet nuget list source --format Detailed` in the
    // user's home directory with the trusted dotnet through
    // TrustRoots.RunDotnetAsync (allowlist environment) and parses the entry
    // whose URL equals TrustedSources.Sy11aGitHubUrl. Falls back to "sy11a"
    // when the user's configuration has no entry for that URL - the restore
    // still works, the user's credentials are simply unused. Only called
    // when a restore is needed, so a run that already has every package on
    // disk never spawns the query.
    //
    // The lookup runs in the user's HOME directory (Linux/macOS: $HOME;
    // Windows: %USERPROFILE%) - the directory that owns the
    // $HOME/NuGet.Config the user maintains. NuGet's config hierarchy
    // walks upward from the lookup directory, so NuGet still reads
    // every parent directory of $HOME and the SDK-default
    // ~/.nuget/NuGet/NuGet.Config as well - the bytes the restore
    // pulls are hash-checked afterwards, so the worst case is which
    // key the user's credentials are matched under; the URL and the
    // package bytes stay the gate's own. A planted NuGet.Config under
    // the run directory (e.g. /tmp) is not consulted for this step.
    //
    // When HOME is unset or does not exist on disk, the lookup is
    // skipped and the call returns TrustedSources.Sy11aFallbackKey
    // (review 4 finding 1): there is no directory whose hierarchy we
    // can stand inside, so a freshly-created temp folder would only
    // reintroduce the /tmp/NuGet.Config residual the trust setup
    // was meant to close.
    //
    // A picked key that equals "nuget.org" (or any other key the temp
    // nuget.config already hardcodes) is refused: the temp config writes
    // <add key="nuget.org" value=...> first, and a duplicate <add key="X"
    // value=sy11a> with X equal to "nuget.org" leaves the second <add> as
    // the effective one, which would route the sy11a feed through the
    // nuget.org URL (or vice versa). Returning null on a refusal lets the
    // caller add a SY-PACKAGES so a silently-wrong restore fails closed.
    // The residual: a parent NuGet.Config can still contribute
    // packageSourceCredentials for the picked key; the bytes the restore
    // pulls are hash-checked afterwards, so the impact is limited to which
    // key the user's credentials are matched under.
    private static async Task<string?> FindSy11aSourceKeyAsync(
        string dotnetPath,
        CancellationToken ct)
    {
        string? lookupDir = CurrentUserHomeDirectory();
        if (lookupDir is null)
        {
            return TrustedSources.Sy11aFallbackKey;
        }

        IReadOnlyList<string> lines = await TrustRoots.RunDotnetAsync(
            lookupDir,
            unsetEnv: null,
            dotnetPath,
            ct,
            "nuget", "list", "source", "--format", "Detailed").ConfigureAwait(false);
        string? currentName = null;
        foreach (string raw in lines)
        {
            string line = raw.TrimEnd();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            // "  1.  <name> [Enabled]" or "  N.  <name> [Disabled]" - the
            // bracketed status is the last token; the name is everything
            // between "<digits><dot><spaces>" and " [".
            int bracket = line.IndexOf(" [", StringComparison.Ordinal);
            if (bracket > 0 && !line.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                int labelEnd = line.IndexOf('.', StringComparison.Ordinal);
                if (labelEnd > 0 && labelEnd < bracket)
                {
                    currentName = line[(labelEnd + 1)..bracket].Trim();
                    continue;
                }
            }

            // URL line: indented, starts with http(s)://.
            if (line.TrimStart().StartsWith("http", StringComparison.OrdinalIgnoreCase)
                && string.Equals(line.Trim(), TrustedSources.Sy11aGitHubUrl, StringComparison.OrdinalIgnoreCase))
            {
                string? candidate = string.IsNullOrWhiteSpace(currentName) ? null : currentName;
                if (candidate is not null && _tempConfigReservedKeys.Contains(candidate))
                {
                    return null;
                }
                return candidate ?? TrustedSources.Sy11aFallbackKey;
            }
        }

        return TrustedSources.Sy11aFallbackKey;
    }

    // The keys NuGetConfigWriter hardcodes in the temp restore nuget.config
    // (review 3 residual a). A picked sy11a-feed key that collides with any
    // of these would leave two <add key="X" .../> entries with the same key
    // in the temp config; the second wins, which would route the sy11a
    // feed to the nuget.org URL (or vice versa). The set currently holds
    // "nuget.org" only; new entries go here when NuGetConfigWriter grows.
    private static readonly IReadOnlySet<string> _tempConfigReservedKeys =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "nuget.org",
        };

    // The user's home directory (Linux/macOS: $HOME; Windows: %USERPROFILE%).
    // Returns null when HOME is unset or does not exist on disk so the
    // caller skips the lookup entirely; review 4 finding 1 closed the
    // old residual where a freshly-created /tmp/sy11a-lint-home-<guid>
    // folder would have stood in for HOME and reopened the planted
    // /tmp/NuGet.Config attack surface.
    private static string? CurrentUserHomeDirectory()
    {
        string? home = Environment.GetEnvironmentVariable("HOME")
            ?? Environment.GetEnvironmentVariable("USERPROFILE");
        return !string.IsNullOrEmpty(home) && Directory.Exists(home) ? home : null;
    }

    // Renders the part of `dotnet restore`'s output that names a failure
    // (defect 5). `dotnet restore`'s first output line is normally the
    // "Determining projects to restore..." spinner - useless for the
    // SY-PACKAGES problem. We pick the first line whose lowercase form
    // contains the substring "error" or starts with "nu" followed by
    // digits (the NuGet error-code prefix, e.g. NU1012, NU1101); when
    // none is found we fall back to the last non-empty line of the
    // output. The rendered line is truncated to 200 characters so a
    // verbose error stays on one log line.
    private static string FormatRestoreFailure(string text)
    {
        string[] lines = text.Split(['\r', '\n'], StringSplitOptions.None);
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length is 0)
            {
                continue;
            }

            string lower = line.ToLowerInvariant();
            if (lower.Contains("error", StringComparison.Ordinal)
                || StartsWithNuErrorCode(lower))
            {
                return line.Length > 200 ? line[..200] : line;
            }
        }

        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string line = lines[i].Trim();
            if (line.Length > 0)
            {
                return line.Length > 200 ? line[..200] : line;
            }
        }

        return "(no restore output)";
    }

    private static bool StartsWithNuErrorCode(string lowercaseLine)
    {
        if (lowercaseLine.Length < 3 || !lowercaseLine.StartsWith("nu", StringComparison.Ordinal))
        {
            return false;
        }

        if (lowercaseLine.Length is 3)
        {
            return false;
        }

        if (!char.IsDigit(lowercaseLine[2]))
        {
            return false;
        }

        for (int i = 3; i < lowercaseLine.Length; i++)
        {
            char c = lowercaseLine[i];
            if (char.IsDigit(c))
            {
                continue;
            }

            return !char.IsLetter(c) && c is not '.';
        }

        return true;
    }
}
