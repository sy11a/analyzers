using System.Collections.Concurrent;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// The profile-mode trust input (case 0006 R-023 + R-060). The resolver wrote the
// verified packages into <tempRoot>/policy/<id>/<version>/ and the gate's own
// sy11a.inject.globalconfig next to the run; everything is hash-verified by
// InjectPackages at resolution time, so the trust decision here trusts the
// location without re-verifying the hashes. InjectGlobalConfigPath and
// InjectGlobalConfigHash are the single source of truth for "the gate's own
// config file in this run": ConfigFileScanner matches the path (ResolveFinal
// equality) AND the SHA-256 of the file's bytes read at scan time, then only
// drops the SY-SEVERITY findings the writer actually wrote. TempRoot gates the
// inject trust to this run's verified copies only: any package directory with
// the same layout under another root stays untrusted. ArchOwnedIds is the
// per-finding exemption list ConfigFileScanner reads here at scan time, so the
// per-line predicate does not need its own reference to GateWorkspace
// (architecture: LintReport cannot depend on Sy11a.Gate.Workspace).
//
// 0006 step 2 round 8 (maintainer 2026-10-17, residual): the build that runs
// AFTER InjectFileWriter.Write can drop or swap files under each
// resolved package directory (same user; read-only bits are reset by a
// rebuild). The trust here closes that residual by hashing every file the
// inject actually loads RIGHT AFTER the writer succeeded (BuildInjector
// computes the snapshot before the build starts) and then RE-READING each
// file's bytes at scan time to verify the recorded hash. A file with a stale
// hash, a missing file, or an unreadable file is untrusted. VerifiedFiles is
// the union dict (real path -> lowercase hex SHA-256); the two sets
// partition the keys by source so each trust method can ask the right subset.
internal sealed record InjectPolicy(
    IReadOnlyList<ResolvedPackage> Packages,
    string InjectGlobalConfigPath,
    string InjectGlobalConfigHash,
    string TempRoot,
    IReadOnlyList<string> ArchOwnedIds,
    IReadOnlyDictionary<string, string> VerifiedFiles,
    IReadOnlySet<string> VerifiedAnalyzerPaths,
    IReadOnlySet<string> VerifiedBuildTransitivePaths)
{
    // Round 11 (ruling 2026-10-17, "findings never stop the build"): the
    // path+hash map for the two DEMOTED globalconfig copies (error lines
    // rewritten to warning) InjectFileWriter wrote under <tempRoot>/inject/
    // demoted/. Both halves are required to trust a file: an exempt path
    // with different bytes (or a different path with the same bytes) is
    // never accepted. The dict's keys are the file's real path
    // (PathHelper.ResolveFinal); the values are the lowercase hex SHA-256
    // the writer computed over the exact bytes it wrote. The trust map
    // starts empty - tests that build an InjectPolicy without going
    // through InjectTrustPolicy.Build will see no demoted trust,
    // exactly as if the inject had no demoted copies (e.g. an old
    // fixture). Adding entries uses the WithDemotedConfig helper below:
    // the record's positional constructor stays untouched so existing
    // call sites (InjectLayout.Policy) compile unchanged.
    public IReadOnlyDictionary<string, string> VerifiedDemotedConfigPaths { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    // Adds one demoted file (real path + recorded hash) to the trust map.
    // Returns a new InjectPolicy so the existing record's immutability
    // contract holds; InjectTrustPolicy.Build only calls this twice
    // per build (main + TestProjects), so the cost is irrelevant.
    public InjectPolicy WithDemotedConfig(string realPath, string hash)
    {
        ArgumentException.ThrowIfNullOrEmpty(realPath);
        ArgumentException.ThrowIfNullOrEmpty(hash);
        Dictionary<string, string> next = new(VerifiedDemotedConfigPaths, StringComparer.Ordinal) { [realPath] = hash };
        return this with { VerifiedDemotedConfigPaths = next };
    }

    // Step 7 R-070: the workspace BannedSymbols.txt COPY the inject writer
    // placed at <tempRoot>/house-rules/BannedSymbols.txt (NOT under
    // <tempRoot>/policy/, which PackageLocation gates as the verified-
    // packages directory; the file the build loads through
    // AdditionalFiles). Both fields are null when the workspace has no
    // BannedSymbols.txt (no house rules; the build never sees the file).
    // A real path + SHA-256 pair is what CheckPipeline records so a
    // build-time swap of the copy (or the whole file going missing) is
    // detected at scan time through the same GetObservedHash mechanism
    // the demoted copies use; mismatched bytes become a SY-TRUST problem
    // (case 0006 step 7 plan point 12). Uses init-only properties
    // (parallel to VerifiedDemotedConfigPaths) so the positional
    // constructor and existing call sites stay unchanged.
    public string? BannedSymbolsCopyPath { get; init; }

    public string? BannedSymbolsCopyHash { get; init; }

    // True when the live build's logger hashed the Csc inputs (build.tool dotnet,
    // hashInputs flag), so a copy the compiler received must carry a matching
    // compile-time hash; false for msbuild mode (binlog replay, no hashes).
    public bool RequireCompileTimeHashes { get; init; }

    // Records the BannedSymbols copy's path and hash on a new InjectPolicy.
    // The caller (InjectTrustPolicy.Build) only invokes this when
    // both arguments are non-empty, which is the "house rules exist" case;
    // the no-house-rules case is "InjectPolicy without these fields set",
    // which FinalizeReportAsync's VerifyBannedSymbolsCopy returns null for
    // without adding any problem. The copy's path is resolved through
    // PathHelper.ResolveFinal at scan time (not here) so the recorded
    // value matches what the bypass scan would see; a symlinked tempRoot
    // (none today, but the same shape the globalconfig and demoted copies
    // support) would not split the verdict across real paths.
    public InjectPolicy WithBannedSymbolsCopy(string path, string hash)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentException.ThrowIfNullOrEmpty(hash);
        return this with { BannedSymbolsCopyPath = path, BannedSymbolsCopyHash = hash };
    }

    // The symlink-resolved TempRoot (PathHelper.ResolveFinal). Resolved once so
    // the trust methods don't re-resolve on every check. null when the temp
    // root is unresolvable; every inject trust method then refuses.
    public string? RealTempRoot { get; } = PathHelper.ResolveFinal(TempRoot);

    // Round 8 (maintainer 2026-10-17, item 6): per-run memoisation of "what
    // hash did this file have at this scan". The same file can be asked many
    // times across the trust methods (IsInjectTrustedAnalyzerPath and
    // IsPackageFile), so one read per file per run keeps the cost bounded
    // without weakening the re-check. The cache lives on the InjectPolicy
    // (not a static field) so it cannot leak across runs in the same process;
    // a null entry means "the file was missing or unreadable when asked" and
    // the trust methods must then refuse the path.
    //
    // Round 9 (security review): CheckPipeline builds one InjectPolicy and
    // passes it to both FinalizeReportAsync calls (first build and retry).
    // A file swapped between the two builds would then be judged by the hash
    // read in the first scan. The cache is cleared at the start of each
    // finalize (ResetObservedHashCache) so each scan re-reads the bytes. The
    // Cache class in PackageSignatureTrust is already a per-scan instance
    // (each EvaluateAsync call constructs a fresh one), so it needs no
    // equivalent reset.
    private readonly ConcurrentDictionary<string, string?> _observedHashes = new(StringComparer.Ordinal);

    // The per-scan SHA-256 of a file at its real path. null on any read
    // failure. The first call reads the bytes; later calls hit the cache.
    // Internal so PackageLocation's trust methods (in the same assembly) can
    // share the cache.
    internal string? GetObservedHash(string resolvedPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(resolvedPath);
        return _observedHashes.GetOrAdd(resolvedPath, static path => FileSha256.ComputeOrNull(path));
    }

    // Round 9 (security review): start a fresh scan by discarding every
    // cached observed hash. The next call to GetObservedHash re-reads the
    // bytes, so a file swapped between scans cannot be judged by the hash
    // read in a previous one. Called by CheckPipeline.FinalizeReportAsync
    // before each finalize so the cache is per-scan, not per-InjectPolicy.
    internal void ResetObservedHashCache() => _observedHashes.Clear();

    // Computes VerifiedFiles + the two source sets in one pass over the resolver's
    // verified file lists (no re-enumeration of the policy copy, no second hash
    // step): every path in AnalyzerDlls and every path in BuildTransitiveFiles
    // is resolved through PathHelper.ResolveFinal, hashed with SHA-256 over its
    // bytes, and added to the dict under its real path. The two sets hold the
    // same real paths partitioned by which list they came from, so each trust
    // method can ask the right subset without iterating the package list.
    // A path that does not resolve or whose bytes cannot be read is omitted:
    // the build can have wiped the copy and the trust check has to fail closed.
    // The hashing helper lives here in LintReport (allowed: @dotnet-host and
    // N:System.Security cover System.IO and System.Security.Cryptography;
    // PathHelper is in Sy11a.Gate which LintReport can use).
    public static (IReadOnlyDictionary<string, string> Files,
        IReadOnlySet<string> AnalyzerPaths,
        IReadOnlySet<string> BuildTransitivePaths)
        Snapshot(IReadOnlyList<ResolvedPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);

        Dictionary<string, string> files = [with(StringComparer.Ordinal)];
        HashSet<string> analyzerPaths = [with(StringComparer.Ordinal)];
        HashSet<string> buildTransitivePaths = [with(StringComparer.Ordinal)];

        foreach (ResolvedPackage package in packages)
        {
            foreach (string dll in package.AnalyzerDlls)
            {
                AddVerified(files, analyzerPaths, dll);
            }

            foreach (string file in package.BuildTransitiveFiles)
            {
                AddVerified(files, buildTransitivePaths, file);
            }
        }

        return (files, analyzerPaths, buildTransitivePaths);
    }

    private static void AddVerified(Dictionary<string, string> files, HashSet<string> bucket, string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        if (PathHelper.ResolveFinal(path) is not { Length: > 0 } resolved)
        {
            return;
        }

        if (!files.ContainsKey(resolved))
        {
            string? hash = FileSha256.ComputeOrNull(resolved);
            if (hash is null)
            {
                return;
            }

            files[resolved] = hash;
        }

        _ = bucket.Add(resolved);
    }
}