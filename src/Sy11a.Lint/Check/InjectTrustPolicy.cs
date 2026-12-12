using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

internal static class InjectTrustPolicy
{
    // 0006 R-023/R-060: turns BuildRequest.Policy (the resolved-and-verified
    // closure from InjectPackages) plus the inject globalconfig path AND its
    // SHA-256 hash into the trust input CheckState and PackageSignatureTrust
    // share (maintainer 2026-10-17, plan-step2 Decisions). The tempRoot gates
    // the inject trust to this run's verified copies: any package directory
    // with the same layout anywhere else stays untrusted. ArchOwnedIds is the
    // per-finding exemption list ConfigFileScanner reads here at scan time, so
    // the per-line predicate does not need its own reference to GateWorkspace
    // (architecture: LintReport cannot depend on Sy11a.Gate.Workspace).
    //
    // Round 8 (maintainer 2026-10-17, residual): the snapshot
    // (InjectPolicy.Snapshot) is computed RIGHT HERE, between InjectFileWriter
    // and the build - the snapshot is the verified-files dict the trust methods
    // re-read at scan time, so it must be taken BEFORE any build can drop or
    // swap a file under the policy directory. null outside profile mode (no
    // Policy, no InjectGlobalConfigPath, no InjectGlobalConfigHash).
    internal static InjectPolicy? Build(BuildRequest request)
    {
        if (request.Policy is null
            || string.IsNullOrEmpty(request.InjectGlobalConfigPath)
            || string.IsNullOrEmpty(request.InjectGlobalConfigHash))
        {
            return null;
        }

        (IReadOnlyDictionary<string, string> verifiedFiles,
            IReadOnlySet<string> verifiedAnalyzers,
            IReadOnlySet<string> verifiedBuildTransitive) = InjectPolicy.Snapshot(request.Policy.Packages);

        InjectPolicy inject = new(
            request.Policy.Packages,
            request.InjectGlobalConfigPath,
            request.InjectGlobalConfigHash,
            request.TempRoot,
            ProfileRuleOwnership.ArchOwnedIds,
            verifiedFiles,
            verifiedAnalyzers,
            verifiedBuildTransitive);

        return RecordOptionalTrustEntries(inject, request) with { RequireCompileTimeHashes = request.BuildTool is BuildTool.Dotnet };
    }

    // Round 11 + step 7: the two demoted globalconfig copies (R-060) and the
    // BannedSymbols copy (R-070) are recorded on the InjectPolicy when the
    // request carries them; a missing pair means the inject did not produce
    // that file (e.g. a workspace without a BannedSymbols.txt -> no house
    // rules), which is the documented "no entry, no trust" case. Each entry
    // goes through WithEntryWhenPresent so the null-empty guard lives in one
    // place and the no-entry case does not reassign `inject` to itself
    // (RCS1212). Extracted from BuildInjectPolicy so the orchestrator stays
    // under the MA0051 60-line cap.
    //
    // 0006 step 4 plan item 15 (S3e2 wiring): the profile overlay joins the
    // same trust map - ConfigFileScanner treats the overlay's `none` lines
    // as bypasses without an entry, so the writer-produced overlay has to be
    // recorded by path and hash. Recorded through WithDemotedConfig (the
    // demoted-copies' helper), the same real-path + recorded-hash shape.
    private static InjectPolicy RecordOptionalTrustEntries(InjectPolicy inject, BuildRequest request)
    {
        inject = WithEntryWhenPresent(
            inject,
            request.InjectDemotedMainConfigPath,
            request.InjectDemotedMainConfigHash,
            static (i, p, h) => i.WithDemotedConfig(p, h));
        inject = WithEntryWhenPresent(
            inject,
            request.InjectDemotedTestProjectsConfigPath,
            request.InjectDemotedTestProjectsConfigHash,
            static (i, p, h) => i.WithDemotedConfig(p, h));
        inject = WithEntryWhenPresent(
            inject,
            request.InjectBannedSymbolsCopyPath,
            request.InjectBannedSymbolsCopyHash,
            static (i, p, h) => i.WithBannedSymbolsCopy(p, h));
        inject = WithEntryWhenPresent(
            inject,
            request.InjectProfileConfigPath,
            request.InjectProfileConfigHash,
            static (i, p, h) => i.WithDemotedConfig(p, h));
        return inject;
    }

    private static InjectPolicy WithEntryWhenPresent(InjectPolicy inject, string? path, string? hash, Func<InjectPolicy, string, string, InjectPolicy> with)
    {
        return string.IsNullOrEmpty(path) || string.IsNullOrEmpty(hash)
            ? inject
            : with(inject, path, hash);
    }

    // 0006 R-023 + round 8 (maintainer 2026-10-17): the analyzer subset of the
    // snapshot the signature cache pre-trusts. The dict shape (real path ->
    // recorded SHA-256) carries the hash the cache re-reads at scan time; the
    // round-7 string-list form trusted the location alone, which a build-time
    // swap could exploit. The signature-cache entry point now takes the dict.
    internal static IReadOnlyDictionary<string, string>? TrustedAnalyzers(InjectPolicy? inject)
    {
        if (inject is null)
        {
            return null;
        }

        Dictionary<string, string> dict = [with(StringComparer.Ordinal)];
        foreach (string realPath in inject.VerifiedAnalyzerPaths)
        {
            if (inject.VerifiedFiles.TryGetValue(realPath, out string? hash) && hash is not null)
            {
                dict[realPath] = hash;
            }
        }

        return dict.Count is 0 ? null : dict;
    }
}
