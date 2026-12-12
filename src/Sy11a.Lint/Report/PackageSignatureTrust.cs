using System.Collections.Concurrent;
using System.Formats.Asn1;
using System.IO.Compression;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// A package in the lint-side packages root
// is a trusted analyzer source when its .nupkg carries a valid Microsoft author
// signature. Before this, any ordinary Microsoft analyzer package in a project made the
// "no untrusted analyzer" rule refuse every allowlisted suppression in it (corpus run: a consumer's microsoft.entityframeworkcore.analyzers
// and microsoft.extensions.logging.abstractions).
//
// What is pinned and why:
//   - the author subject: only "CN=Microsoft Corporation, O=Microsoft Corporation,
//     L=Redmond, S=Washington, C=US" may sign as author. A repository signature
//     (nuget.org counter-signing, e.g. Meziantou: commitment type proof-of-receipt,
//     OID 1.2.840.113549.1.9.16.6.2) or a foreign author (e.g. xUnit's .NET Foundation
//     certificate) stays untrusted.
//   - the root(s) the author chain must end in: SHA-256 thumbprints in
//     _pinnedRootThumbprints, each with the root subject in a comment. The chains were
//     taken once from the real .signature.p7s of microsoft.entityframeworkcore.analyzers
//     10.0.4 and microsoft.extensions.logging.abstractions 10.0.11 (scratch program in
//     the fix-24 inbox folder); both end in the same DigiCert root.
//   - the leaf fingerprint is deliberately NOT pinned: Microsoft rotates the code-signing
//     certificate (the current leaf expires 2026-10-18). On refusal the leaf's SHA-256
//     thumbprint is recorded in the message instead.
//
// The package is verified end to end per run: `dotnet nuget verify --all` (the trusted
// dotnet, the allowlisted environment, a fresh working root of the gate's own outside the
// repository so a repo nuget.config cannot add trusted signers, 30 s timeout, kill tree)
// proves the signature chain and the package integrity; the p7s commitment type and author
// subject prove the Microsoft author identity; and the analyzer dll on disk must be
// byte-identical to the entry in the verified nupkg. #1340: the id and version come
// from the folder path, so the signed package must also name them itself - the verified
// copy holds exactly one root-level *.nuspec (no '/' in its entry name, at most 1 MiB,
// parsed with DTDs prohibited and no resolver), and its metadata/id (OrdinalIgnoreCase)
// and metadata/version (both sides through SignedNuspecIdentity.NormalizeVersion) must equal the path's;
// a missing, unreadable or different nuspec refuses with "id or version differs from the
// signed package", so a genuine signed nupkg filed under another id or version is not
// trusted. Results are cached per (id,
// version) for the run: at most one verify per package per run, and a verify timeout is
// an untrusted verdict in the message, never a crash.
//
// #1064: the verification answers to a config the gate wrote itself and to nothing
// above the working root. The gate writes its own nuget.config in the working root and
// points the verify at it (--configfile), so a stray config in a parent directory
// (any user, any process) can no longer add a trusted signer, change the signature
// validation mode or move a package source into the answer. The working root is
// the gate's private root - under the user's cache root or runtime directory,
// writable by the gate's user alone - and, when the home cannot give one, the
// run's own tree, which only a command that names its own config (--configfile)
// may stand in. The two answers
// are kept apart: the verdict about the package's signature stays the verdict
// ("signature invalid"), while a verify that cannot answer (the tool or its config
// failed) is the gate's failure - the SY-TRUST tool problem, exit 2 - and never a
// "signature invalid" line. A gate failure is reported once: the candidates of the
// package carry no verdict about their signature, so no "untrusted analyzer" finding
// stands beside the SY-TRUST problem.
//
// This trust applies only to the "no untrusted analyzer in the project" rule
// (SuppressorAllowlist): it does not make a package a suppressor source for the
// allowlist, a policy analyzer, or the policy package. Content hashes of our own pinned
// analyzers remain the follow-up.
internal static partial class PackageSignatureTrust
{
    // The only author subject the lint accepts (as printed by X509Certificate2.Subject).
    private const string MicrosoftAuthorSubject =
        "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    // Pinned Microsoft code-signing roots: the author chain must end in one of these
    // (SHA-256 thumbprint of the root certificate, upper-case hex). The root subject is
    // in the comment so a rotation of the root can be reviewed against it.
    private static readonly string[] _pinnedRootThumbprints =
    [
        // CN=DigiCert Trusted Root G4, OU=www.digicert.com, O=DigiCert Inc, C=US
        "552F7BDCF1A7AF9E6CE672017F4F12ABF77240C78E761AC203D1D9D20AC89988",
    ];

    // The signed attribute that carries the commitment type (NuGet signed-package
    // specification): id-aa-ets-commitmentType. Real NuGet packages use this OID;
    // 1.2.840.113549.1.9.16.2.9 is id-aa-equivalentLabels (RFC 2634), not a commitment
    // type, so it is not accepted here (M4 review 10 finding 4).
    private const string CommitmentTypeAttributeOidEts = "1.2.840.113549.1.9.16.2.16";

    // Commitment type proof-of-origin = author signature (NuGet signed-package
    // specification). Proof-of-receipt (1.2.840.113549.1.9.16.6.2) marks a repository
    // signature; anything that is not proof-of-origin is refused as "no author
    // signature" below, so the receipt OID is only documented here.
    private const string ProofOfOriginOid = "1.2.840.113549.1.9.16.6.1";

    private const string SignatureEntryName = ".signature.p7s";

    // Refusal reasons (wording fixed by review).
    private const string NoAuthorSignature = "no author signature";
    private const string AuthorNotMicrosoft = "author is not Microsoft";
    private const string SignatureInvalid = "signature invalid";
    private const string DllDiffers = "dll differs from the signed package";
    private const string InvalidPackageId = "invalid package id";
    private const string IdentityDiffers = "id or version differs from the signed package";

    // The refusal reason of a gate failure (#1064): the verification could not
    // run, so the gate has no verdict about the package. It is never a
    // "signature invalid" line - the tool's failure and the package's verdict
    // are two different answers.
    private const string VerificationFailed = "the signature verification could not run";

    // The package's per-roslyn-band analysis DLL subfolder (e.g. roslyn4.4). Source-
    // generated so the lint's own analyzers are happy (MA0110).
    [GeneratedRegex(@"^roslyn\d+\.\d+$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex BandRegex { get; }

    // Plain NuGet version segment: <major>.<minor>.<patch> with an optional pre-release
    // tag (same shape as PackageLocation.PlainVersionRegex). Source-generated (MA0110);
    // ExplicitCapture so the unneeded capture group does not fire MA0023.
    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex PlainVersionRegex { get; }

    // Plain NuGet package id: letters, digits, '_', '.', '-'. The id comes from a path
    // segment under the packages root (untrusted disk content) and reaches file names;
    // anything outside this alphabet is refused before any file or process work for the
    // package. Source-generated (MA0110).
    [GeneratedRegex(@"^[A-Za-z0-9_.-]+$", RegexOptions.NonBacktracking)]
    private static partial Regex PackageIdRegex { get; }

    // One analyzer dll that could be trusted through its package's author signature:
    // the resolved dll path under the packages root, and the same file's path inside
    // the nupkg (the relative path without the <id>/<version> prefix; zip entries use
    // forward slashes).
    internal sealed record Candidate(string Id, string Version, string ResolvedPath, string ZipEntryPath);

    // Run the signature trust evaluation over every analyzer the projects load. Returns
    // a per-run cache; empty (and with no process spawned) when the trust roots are not
    // valid or no analyzer matches the candidate shape. 0006 R-023: profile mode
    // pre-marks every analyzed DLL of the resolved inject packages as signature-verified
    // (the resolver already ran the verify for the two Microsoft-authored entries; the
    // other packages are trusted by pin/location, not by signature). The cache then
    // treats a path in `preTrustedAnalyzers` as a trusted analyzer, mirroring the
    // signature path's verdict.
    //
    // Round 8 fix (item 8): one overload instead of round 6's
    // `preTrustedAnalyzerPaths = null, CancellationToken ct = default` (which
    // broke the test files that call EvaluateAsync(..., ct) positionally) and
    // instead of the pair of overloads (the four-arg one, which only added
    // `preTrustedAnalyzers: null`, and this five-arg one). The five-arg
    // overload carries the snapshot dict; a caller with no snapshot passes
    // `preTrustedAnalyzers: null`. CA1068 forbids putting
    // CancellationToken after another parameter, so the snapshot param has to
    // come BEFORE ct - this is the overload form the brief permits as the
    // alternative to "optional parameter after ct". The dict carries the
    // recorded hash so the cache can RE-VERIFY the bytes at scan time, not just
    // the location (maintainer 2026-10-17: the build can drop or swap a file
    // between ResolvePolicyAsync and the report scan; a location-only trust
    // would let a swapped DLL sail through).
    public static async Task<Cache> EvaluateAsync(TrustRoots trust, string dotnetPath,
        IReadOnlyList<CompiledProject> projects, IReadOnlyDictionary<string, string>? preTrustedAnalyzers,
        CancellationToken ct = default)
    {
        Cache cache = new(trust);
        RecordInjectTrustedAnalyzers(cache, preTrustedAnalyzers);
        if (!trust.Valid || string.IsNullOrEmpty(dotnetPath))
        {
            return cache;
        }

        Dictionary<(string Id, string Version), List<Candidate>> packages = CollectCandidates(trust, projects, cache);
        if (packages.Count is 0)
        {
            return cache;
        }

        // #1368 C8: the verifies are the `verify` phase (a stderr line only).
        // #1368 C4a: the packages are verified at once,
        // NuGetSignatureVerify.Parallelism at a time (OrderedFanOut). Each
        // package keeps its own fresh private root, its own config, its own
        // process and environment (EvaluatePackageGroupAsync), and the
        // per-package work writes nothing shared: it only returns its outcome.
        // The cache is written afterwards, serially and in the packages' own
        // order, so the SY-TRUST message and the reasons read the same as the
        // one-after-the-other run. Every package is still verified: a refusal
        // or a gate failure is an outcome, not an exception, so it stops
        // nothing. An exception (the run's cancellation) cancels the verifies
        // still running - their process trees are killed - and every one is
        // awaited before it is rethrown, so no verify outlives the call.
        KeyValuePair<(string Id, string Version), List<Candidate>>[] groups = [.. packages];
        PackageGroupOutcome[] outcomes = await PhaseTiming.TimeAsync(
            "verify",
            async () => await OrderedFanOut.RunAsync(
                groups,
                NuGetSignatureVerify.Parallelism,
                async (package, token) => await EvaluatePackageGroupAsync(trust, dotnetPath, package, token).ConfigureAwait(false),
                ct).ConfigureAwait(false)).ConfigureAwait(false);
        foreach (PackageGroupOutcome outcome in outcomes)
        {
            outcome.RecordInto(cache);
        }

        return cache;
    }

    // 0006 R-023 + maintainer 2026-10-17: every analyzer DLL that lives under a
    // resolved inject package is recorded with its pre-build SHA-256 (the hash the
    // snapshot computed BEFORE the build started). The cache treats the path as
    // signature-trusted only while the on-disk bytes still match that recorded
    // hash; the per-run hash re-read is what closes the build-time swap residual.
    private static void RecordInjectTrustedAnalyzers(Cache cache, IReadOnlyDictionary<string, string>? preTrustedAnalyzers)
    {
        if (preTrustedAnalyzers is null || preTrustedAnalyzers.Count is 0)
        {
            return;
        }

        foreach (KeyValuePair<string, string> entry in preTrustedAnalyzers)
        {
            string resolvedPath = entry.Key;
            string recordedHash = entry.Value;

            if (PathHelper.HasUntrustedSpelling(resolvedPath))
            {
                continue;
            }

            if (PathHelper.ResolveFinal(resolvedPath) is not { Length: > 0 } resolved || string.IsNullOrEmpty(recordedHash))
            {
                continue;
            }

            cache.RecordTrustedLocation(resolved, recordedHash);
        }
    }

    // Group the candidate analyzer dlls of all projects by package (id lower-case as
    // NuGet writes it, version as the path segment). The same entry-point rule as
    // SuppressorAllowlist: a raw path with a `.` or `..` segment is consumer-controlled
    // and never a candidate. An id outside the plain alphabet is recorded untrusted
    // here, before any file or process work for its package.
    private static Dictionary<(string Id, string Version), List<Candidate>> CollectCandidates(
        TrustRoots trust, IReadOnlyList<CompiledProject> projects, Cache cache)
    {
        Dictionary<(string Id, string Version), List<Candidate>> packages = [with(EqualityComparer<(string, string)>.Default)];
        foreach (CompiledProject project in projects)
        {
            foreach (string analyzer in project.Analyzers)
            {
                if (PathHelper.HasUntrustedSpelling(analyzer))
                {
                    continue;
                }

                if (!TryGetCandidate(trust, PathHelper.NormalizeAbsolute(analyzer), out Candidate? candidate))
                {
                    continue;
                }

                if (!PackageIdRegex.IsMatch(candidate.Id))
                {
                    cache.Record(candidate, InvalidPackageId);
                    continue;
                }

                (string, string) key = (candidate.Id, candidate.Version);
                if (!packages.TryGetValue(key, out List<Candidate>? list))
                {
                    list = [];
                    packages[key] = list;
                }

                list.Add(candidate);
            }
        }

        return packages;
    }

    private static async Task<PackageGroupOutcome> EvaluatePackageGroupAsync(TrustRoots trust, string dotnetPath,
        KeyValuePair<(string Id, string Version), List<Candidate>> package, CancellationToken ct)
    {
        // The verify runs in a gate-owned working root of its own, outside the
        // repository (with the allowlisted environment): a repository nuget.config
        // must not be able to add trusted signers or feeds to the verification, and
        // one package's verify must not see another package's copy. The root holds
        // the config the gate wrote, and the verification answers to that config
        // and to nothing above the root (#1064). The directory lives until the dll
        // integrity check has read the copy.
        (string? workingDirectory, string? refusal) = CreateGateWorkingRoot(trust);
        if (workingDirectory is null)
        {
            // The gate's own private root could not be created: the verification
            // must not run in a place another account can write to, so the run has
            // no verdict about the package (#1064).
            return NoPrivateRoot(package.Value, refusal);
        }

        try
        {
            PackageVerdict verdict = await EvaluatePackageAsync(trust, dotnetPath, workingDirectory,
                package.Key.Id, package.Key.Version, ct).ConfigureAwait(false);

            if (verdict.GateFailure)
            {
                // The gate's own failure (#1064): the run has no verdict about the
                // package, so the report carries the SY-TRUST tool problem and the
                // run exits 2. The candidates keep the neutral reason (the gate's
                // failure, never a verdict about a signature) and are marked as "no
                // verdict": the SY-SUPPRESS rule does not call them untrusted
                // analyzers, so the run reports the SY-TRUST problem and no
                // "untrusted analyzer" finding beside it.
                return PackageGroupOutcome.NoVerdict(package.Value, verdict.Reason ?? VerificationFailed);
            }

            List<string?> reasons = [];
            foreach (Candidate candidate in package.Value)
            {
                string? dllReason = verdict.Reason is null && verdict.Nupkg is not null
                    ? CheckDllIntegrity(verdict.Nupkg, candidate, trust)
                    : null;
                reasons.Add(verdict.Reason ?? dllReason);
            }

            return PackageGroupOutcome.Verdicts(package.Value, reasons);
        }
        finally
        {
            try { Directory.Delete(workingDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // The gate's own private root could not be created: the verification must
    // not run in a place another account can write to, so the run has no
    // verdict about the package (#1064). The refusal names the directory at
    // fault and the fix, and the candidates are marked the way the gate
    // failure above marks them: no verdict, so the SY-SUPPRESS rule does not
    // call them untrusted analyzers beside the SY-TRUST problem.
    private static PackageGroupOutcome NoPrivateRoot(List<Candidate> candidates, string? refusal)
        => PackageGroupOutcome.NoVerdict(candidates, $"{VerificationFailed}: the gate could not own a private directory for the signature verification: {refusal}");

    // Candidate shape (same exact-depth / symlink / `.`-`..` rules as
    // the rest of PackageLocation): <id>/<plain version>/analyzers/dotnet/cs/<file>.dll
    // or <id>/<plain version>/analyzers/dotnet/<roslynX.Y>/cs/<file>.dll, resolved
    // through symlinks, not under the repository, strictly under the lint-side packages
    // root; <file> is a .dll that is not a satellite (*.resources.dll).
    internal static bool TryGetCandidate(TrustRoots trust, string normalized, [NotNullWhen(true)] out Candidate? candidate)
    {
        candidate = null;
        if (!trust.Valid || PathHelper.HasUntrustedSpelling(normalized))
        {
            return false;
        }

        if (!TrustRoots.TryPlaceUnderPackagesRoot(normalized, trust.PackagesRoot, trust.RepositoryRoot,
            out string? resolved, out string? packagesRoot))
        {
            return false;
        }

        // The candidate must stay strictly under the packages root: the packages
        // root itself is refused (a candidate is a dll under <id>/<version>/..., so
        // a resolved path equal to the root is not one).
        if (string.Equals(resolved, packagesRoot, TrustRoots.PathComparison))
        {
            return false;
        }

        return TryMatchCandidateShape(resolved, Path.GetRelativePath(packagesRoot, resolved), out candidate);
    }

    private static bool TryMatchCandidateShape(string resolved, string relative, [NotNullWhen(true)] out Candidate? candidate)
    {
        candidate = null;
        string[] segments = PathHelper.SplitSegments(relative);
        int csIndex;
        if (segments.Length is 6)
        {
            csIndex = 4;
        }
        else if (segments.Length is 7)
        {
            csIndex = 5;
        }
        else
        {
            return false;
        }

        if (!string.Equals(segments[2], "analyzers", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(segments[3], "dotnet", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(segments[csIndex], "cs", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!PlainVersionRegex.IsMatch(segments[1]))
        {
            return false;
        }

        if (segments.Length is 7 && !BandRegex.IsMatch(segments[4]))
        {
            return false;
        }

        string file = segments[^1];
        if (!file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || file.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        candidate = new Candidate(segments[0], segments[1], resolved, string.Join('/', segments[2..]));
        return true;
    }

    // The answer about one package: the refusal reason (null when the package
    // carries a valid Microsoft author signature - the caller still has to check
    // the dll bytes), the verified nupkg copy, and whether the answer is the
    // gate's failure rather than a verdict about the signature (#1064). A gate
    // failure never reads as a signature verdict: the run has no verdict about
    // the package, and the report carries the SY-TRUST tool problem.
    internal readonly record struct PackageVerdict(string? Reason, string? Nupkg, bool GateFailure)
    {
        // The package is refused for a reason of its own (no author signature,
        // an author that is not Microsoft, a signature that does not verify).
        public static PackageVerdict Refusal(string reason) => new(Reason: reason, Nupkg: null, GateFailure: false);

        // The verification could not run: the tool or its config failed.
        public static PackageVerdict GateFailed(string reason) => new(Reason: reason, Nupkg: null, GateFailure: true);

        // The package carries a valid Microsoft author signature.
        public static PackageVerdict Trusted(string nupkg) => new(Reason: null, Nupkg: nupkg, GateFailure: false);
    }

    // One package verdict: (reason, nupkg). reason is null when the package carries a
    // valid Microsoft author signature (the caller still has to check the dll bytes);
    // otherwise it is the refusal reason and nupkg is null. M4 review 10 finding 8:
    // the nupkg on disk is opened three times (verify, the p7s read, the entry hash),
    // so it is copied once into the private temp directory and every step reads the
    // copy; a swap of the original after the copy cannot split the verdict.
    //
    // R-023: internal so InjectPackages reuses the same signature-verification
    // step on its two Microsoft-authored packages (VS Threading, BannedApi).
    internal static async Task<PackageVerdict> EvaluatePackageAsync(TrustRoots trust,
        string dotnetPath, string workingDirectory, string id, string version, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // The nupkg of the package, copied into the gate's working root: the copy
        // is what the verify reads, and its path can never be read as an option.
        (string? reason, string? copyPath) = CopyPackageNupkg(trust, id, version, workingDirectory);
        if (reason is not null)
        {
            return PackageVerdict.Refusal(reason);
        }

        // M4 review 10 finding 2: read the signature entry BEFORE `dotnet nuget verify`.
        // A package without a .signature.p7s has no author signature, and running verify
        // for it would only report "signature invalid" with an empty detail (verify's
        // NU3004 text goes to stdout).
        byte[]? signature = TryReadSignatureEntry(copyPath!);
        if (signature is null)
        {
            return PackageVerdict.Refusal(NoAuthorSignature);
        }

        // The config the gate wrote, in the working root the verify runs in (#1064):
        // the verification answers to it and to nothing above the root.
        string? configPath = GateNuGetConfig.Write(workingDirectory);
        if (configPath is null)
        {
            return PackageVerdict.GateFailed(
                $"{VerificationFailed}: the gate could not write its own nuget.config in {workingDirectory}");
        }

        ct.ThrowIfCancellationRequested();
        NuGetSignatureVerify.VerifyOutcome verify = await NuGetSignatureVerify
            .RunAsync(workingDirectory, dotnetPath, copyPath!, configPath, ct).ConfigureAwait(false);
        if (verify.TimedOut)
        {
            return PackageVerdict.Refusal(FormatTimeoutReason());
        }

        if (verify.GateFailure)
        {
            // The tool or its config did not answer: the gate's failure, never a
            // verdict about the package (#1064).
            return PackageVerdict.GateFailed($"{VerificationFailed}: {verify.Detail}");
        }

        if (!verify.Succeeded)
        {
            return PackageVerdict.Refusal(verify.Detail is null ? SignatureInvalid : $"{SignatureInvalid} ({verify.Detail})");
        }

        // #1340: the signed package must name the id and version the path claims (the
        // nuspec rule in the header; the reading lives in SignedNuspecIdentity).
        string? refusal = InspectAuthorSignature(signature)
            ?? (SignedNuspecIdentity.Matches(copyPath!, id, version) ? null : IdentityDiffers);
        return refusal is null ? PackageVerdict.Trusted(copyPath!) : PackageVerdict.Refusal(refusal);
    }

    // The package's nupkg, copied into the gate's working root. The copy has the
    // fixed name `package.nupkg` in the package's own fresh temp directory: the path
    // handed to `dotnet nuget verify` is then absolute under a generated directory
    // (always starting with '/' or a drive letter), so it can never be read as an
    // option regardless of the id or version on disk.
    //
    // The answer is the refusal reason (null when the copy is there) and the copy's
    // path. M-3 (#962): the package is read at the run's EFFECTIVE packages root -
    // when the restore wrote the packages into the .nuget throwaway, the nupkg on
    // disk lives there and the real root is empty of it by construction. The warm
    // case's member equals PackagesRoot, so nothing changes there.
    private static (string? Reason, string? CopyPath) CopyPackageNupkg(TrustRoots trust, string id, string version, string workingDirectory)
    {
        if (PathHelper.ResolveFinal(trust.EffectivePackagesRoot) is not { Length: > 0 } packagesRoot)
        {
            return ("the packages root cannot be resolved", null);
        }

        string packageDir = Path.Combine(packagesRoot, id, version);
        if (!TryFindNupkg(packageDir, id, version, out string nupkgPath))
        {
            // No <id>.<version>.nupkg in the package folder: nothing to verify, so
            // there is no author signature we can accept.
            return (NoAuthorSignature, null);
        }

        string copyPath = Path.Combine(workingDirectory, "package.nupkg");
        if (!TryCopyNupkg(nupkgPath, copyPath))
        {
            return (SignatureInvalid, null);
        }

        return (null, copyPath);
    }

    // Copies the nupkg into the private temp directory for verification; false when
    // the copy fails, which the caller treats as an invalid signature.
    private static bool TryCopyNupkg(string nupkgPath, string copyPath)
    {
        try
        {
            File.Copy(nupkgPath, copyPath, overwrite: true);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private static string FormatTimeoutReason()
        => $"signature verification timed out after {NuGetSignatureVerify.VerifyTimeout.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture)}s";

    // The author-signature identity check on the verified package. Returns null when
    // the primary signer is an author signature (proof of origin) by the pinned
    // Microsoft subject whose chain ends in a pinned Microsoft code-signing root;
    // otherwise the refusal reason.
    private static string? InspectAuthorSignature(byte[] signature)
    {
        SignedCms cms = new();
        try
        {
            cms.Decode(signature);
        }
        catch (CryptographicException)
        {
            return $"{SignatureInvalid} (the package signature is malformed)";
        }

        // M4 review 10 finding 1: exactly one signer. The repository signature is a
        // countersignature inside SignerInfos[0], so an author-signed package has one
        // signer; anything else (none, or several) is not an author signature we pin.
        if (cms.SignerInfos.Count is not 1 || !IsAuthorSignature(cms.SignerInfos[0]))
        {
            // No commitment type at all, or not proof-of-origin: the primary signature
            // is unsigned or a repository signature (e.g. Meziantou), not an author
            // signature.
            return NoAuthorSignature;
        }

        X509Certificate2? author = cms.SignerInfos[0].Certificate;
        if (author is null)
        {
            return $"{AuthorNotMicrosoft} (the author certificate is not embedded in the package signature)";
        }

        string leafThumbprint = Convert.ToHexString(author.GetCertHash(HashAlgorithmName.SHA256));
        if (!string.Equals(author.Subject, MicrosoftAuthorSubject, StringComparison.Ordinal))
        {
            return $"{AuthorNotMicrosoft} (author certificate '{author.Subject}', SHA-256 {leafThumbprint})";
        }

        return ChainsToPinnedRoot(cms.Certificates, author);
    }

    // The chain half of the identity check, over the certificates the p7s itself
    // carries (no system store lookups, no downloads, no revocation): an author-signed
    // package must carry everything needed to walk up to its root. `dotnet nuget
    // verify` is the signature and integrity check; this method only decides that the
    // author certificate is the pinned subject and that its chain REACHES a pinned
    // root. Build's boolean is ignored on purpose - on a host whose system store does
    // not trust the public root the chain still assembles fully (UntrustedRoot only
    // marks the root). M4 review 10 finding 1: .NET assembles the whole chain and
    // reports a bad link as an element status (e.g. NotSignatureValid), it does not
    // stop short of the root - so every element's statuses must be checked, and any
    // status beyond NoError / UntrustedRoot / NotTimeValid refuses. NotTimeValid stays
    // allowed: the current Microsoft leaf is short-lived and verify checks the signing
    // time against the timestamp. `internal static` for the forged-leaf test.
    internal static string? ChainsToPinnedRoot(X509Certificate2Collection extraCertificates, X509Certificate2 author)
    {
        using X509Chain chain = new();
        chain.ChainPolicy.ExtraStore.AddRange(extraCertificates);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        _ = chain.Build(author);

        string leafThumbprint = Convert.ToHexString(author.GetCertHash(HashAlgorithmName.SHA256));
        string refusal =
            $"{AuthorNotMicrosoft} (the author certificate does not chain to a pinned Microsoft code-signing root; leaf SHA-256 {leafThumbprint})";

        foreach (X509ChainElement element in chain.ChainElements)
        {
            foreach (X509ChainStatus status in element.ChainElementStatus)
            {
                if (status.Status is not (X509ChainStatusFlags.NoError
                    or X509ChainStatusFlags.UntrustedRoot
                    or X509ChainStatusFlags.NotTimeValid))
                {
                    return refusal;
                }
            }
        }

        bool pinnedRoot = chain.ChainElements.Count >= 2
            && _pinnedRootThumbprints.Contains(
                Convert.ToHexString(chain.ChainElements[^1].Certificate.GetCertHash(HashAlgorithmName.SHA256)),
                StringComparer.OrdinalIgnoreCase);
        return pinnedRoot ? null : refusal;
    }

    // True when the primary signer carries a commitment-type-indication attribute whose
    // value names proof-of-origin (the author signature). Repository signatures carry
    // proof-of-receipt; a signature with neither is not an author signature.
    private static bool IsAuthorSignature(SignerInfo signer)
    {
        bool isAuthor = false;
        foreach (CryptographicAttributeObject attribute in signer.SignedAttributes)
        {
            string? oid = attribute.Oid.Value;
            if (!string.Equals(oid, CommitmentTypeAttributeOidEts, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (AsnEncodedData value in attribute.Values)
            {
                if (ContainsCommitmentTypeOid(value, ProofOfOriginOid))
                {
                    isAuthor = true;
                    break;
                }
            }

            if (isAuthor)
            {
                break;
            }
        }

        return isAuthor;
    }

    // CommitmentTypeIndication ::= SEQUENCE { commitmentTypeId OID, ... }: the first
    // element of the sequence IS the commitment type OID, so only that one is compared
    // (M4 review 10 finding 4).
    private static bool ContainsCommitmentTypeOid(AsnEncodedData value, string expectedOid)
    {
        try
        {
            AsnReader reader = new(value.RawData, AsnEncodingRules.DER);
            AsnReader sequence = reader.ReadSequence();
            Asn1Tag tag = sequence.PeekTag();
            return tag.TagClass is TagClass.Universal
                && tag.TagValue is (int)UniversalTagNumber.ObjectIdentifier
                && string.Equals(sequence.ReadObjectIdentifier(), expectedOid, StringComparison.Ordinal);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    // The package folder must hold exactly one <id>.<version>.nupkg (lower-case, as
    // NuGet writes it). Any other layout (no nupkg, several, a different name) is not a
    // verifiable package.
    private static bool TryFindNupkg(string packageDir, string id, string version, [NotNullWhen(true)] out string nupkgPath)
    {
        nupkgPath = string.Empty;
        string expectedName = $"{id.ToLowerInvariant()}.{version}.nupkg";
        List<string> found = [];
        try
        {
            foreach (string file in Directory.EnumerateFiles(packageDir, "*"))
            {
                if (file.EndsWith(".nupkg", StringComparison.Ordinal))
                {
                    found.Add(file);
                }
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        if (found.Count is not 1)
        {
            return false;
        }

        if (!string.Equals(Path.GetFileName(found[0]), expectedName, StringComparison.Ordinal))
        {
            return false;
        }

        nupkgPath = found[0];
        return true;
    }

    // Byte-identity of the on-disk analyzer dll and the entry of the same relative path
    // inside the verified nupkg (SHA-256 of both). Any failure to read either side is
    // the refusal reason, never an exception. M-3 (#962): the dll is read at the
    // run's effective packages-root spelling - the candidate's resolved path is the
    // $HOME spelling the sandbox mounted (what the build loaded), and when the
    // restore wrote the packages into the .nuget throwaway, those bytes live at the
    // throwaway's spelling, not at the real (empty) root.
    private static string? CheckDllIntegrity(string nupkgPath, Candidate candidate, TrustRoots trust)
    {
        string? diskHash = ComputeSha256File(trust.ToEffectivePackagesRootSpelling(candidate.ResolvedPath));
        if (diskHash is null)
        {
            return DllDiffers;
        }

        string? packageHash = ComputeSha256ZipEntry(nupkgPath, candidate.ZipEntryPath);
        if (packageHash is null)
        {
            return DllDiffers;
        }

        return string.Equals(diskHash, packageHash, StringComparison.OrdinalIgnoreCase) ? null : DllDiffers;
    }

    private static string? ComputeSha256File(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static string? ComputeSha256ZipEntry(string nupkgPath, string entryPath)
    {
        try
        {
            using FileStream stream = File.OpenRead(nupkgPath);
            using ZipArchive archive = new(stream, ZipArchiveMode.Read);
            ZipArchiveEntry? entry = archive.GetEntry(entryPath);
            if (entry is null)
            {
                return null;
            }

            using Stream entryStream = entry.Open();
            return Convert.ToHexString(SHA256.HashData(entryStream));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static byte[]? TryReadSignatureEntry(string nupkgPath)
    {
        try
        {
            using FileStream stream = File.OpenRead(nupkgPath);
            using ZipArchive archive = new(stream, ZipArchiveMode.Read);
            ZipArchiveEntry? entry = archive.GetEntry(SignatureEntryName);
            if (entry is null)
            {
                return null;
            }

            using MemoryStream memory = new();
            using Stream entryStream = entry.Open();
            entryStream.CopyTo(memory);
            return memory.ToArray();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    // The gate's own working root for one verification (#1064): a fresh directory
    // under the user's cache root or runtime directory, writable by the gate's
    // user alone. A home
    // that cannot give one falls back to the run's own private tree (the trust
    // roots carry it) - allowed only because the verify names its own config. The answer is the resolved root or the refusal that names
    // the directory at fault and the fix: the verification then does not run at
    // all, and the run reports the gate's failure.
    private static (string? Root, string? Refusal) CreateGateWorkingRoot(TrustRoots trust)
    {
        return GateNuGetConfig.CreatePrivateRoot("nuget-verify", trust.RepositoryRoot,
            runTempRootOfACommandThatNamesItsOwnConfig: trust.RunTempRoot);
    }

    // The per-run verdict store. The verify + author check runs once per (id, version);
    // the dll byte-identity verdict is per resolved dll path (a project can load more
    // than one dll of the same package, and each must match its own nupkg entry).
    internal sealed class Cache
    {
        private readonly TrustRoots _trust;
        private readonly ConcurrentDictionary<string, Candidate> _candidates;
        private readonly ConcurrentDictionary<string, string?> _reasons;

        // The pre-build SHA-256 for every inject-trusted analyzer path (the
        // snapshot the BuildPipeline computed right after InjectFileWriter.Write).
        // The cache re-reads the file's bytes at lookup time and compares against
        // this value - a swap, drop or write error between the snapshot and the
        // scan is therefore untrusted (maintainer 2026-10-17). The dict is the
        // input of RecordTrustedLocation; an empty / missing entry means the path
        // was injected as a "trust the location, not a snapshot" (the round 7 shape)
        // and is kept as a fallback for callers that pre-date round 8.
        private readonly ConcurrentDictionary<string, string> _trustedHashes;

        // Per-run memoisation of "what hash did the bytes have at this scan". The
        // same path can be asked many times across the report - one file read per
        // path per run keeps the cost bounded without weakening the re-check
        // (item 6).
        private readonly ConcurrentDictionary<string, string> _observedHashes;

        // The gate's failures of the run (#1064): a verification that could not run
        // (the tool or its config failed) is the gate's failure, not a verdict about
        // a package. The report carries them as the SY-TRUST tool problem, so the
        // run exits 2 instead of judging the analyzer.
        private readonly ConcurrentQueue<string> _gateFailures = new();

        // The candidates whose package's verification could not run (#1064): the
        // gate has no verdict about them, so the SY-SUPPRESS rule does not report
        // them as untrusted analyzers - the run reports the SY-TRUST problem and
        // exits 2 instead of reporting the same failure twice.
        private readonly ConcurrentDictionary<string, byte> _noVerdict;

        public Cache(TrustRoots trust)
        {
            _trust = trust;
            StringComparer comparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            _candidates = new ConcurrentDictionary<string, Candidate>(comparer);
            _reasons = new ConcurrentDictionary<string, string?>(comparer);
            _trustedHashes = new ConcurrentDictionary<string, string>(comparer);
            _observedHashes = new ConcurrentDictionary<string, string>(comparer);
            _noVerdict = new ConcurrentDictionary<string, byte>(comparer);
        }

        internal void Record(Candidate candidate, string? reason)
        {
            _candidates[candidate.ResolvedPath] = candidate;
            _reasons[candidate.ResolvedPath] = reason;
        }

        // The gate's failure of one package's verification (#1064).
        internal void RecordGateFailure(string message) => _gateFailures.Enqueue(message);

        // The candidate of a package whose verification could not run (#1064): the
        // path is remembered with the gate's neutral reason (the gate's failure,
        // never a verdict about a signature) and marked as "no verdict", so the
        // SY-SUPPRESS rule skips it instead of reporting it as an untrusted
        // analyzer beside the SY-TRUST problem.
        internal void RecordNoVerdict(Candidate candidate, string reason)
        {
            Record(candidate, reason);
            _noVerdict[candidate.ResolvedPath] = 0;
        }

        // True when the gate has no verdict about the analyzer at `normalizedPath`
        // because its package's verification could not run (#1064).
        public bool HasNoVerdict(string normalizedPath)
        {
            if (PathHelper.ResolveFinal(normalizedPath) is not { } resolved)
            {
                return false;
            }

            return _noVerdict.ContainsKey(resolved);
        }

        // The SY-TRUST tool problem of the run, or null when every verification
        // answered. The run then exits 2: the gate has no verdict about the
        // analyzer, so it does not judge it.
        public ToolProblem? GateProblem()
        {
            if (_gateFailures.IsEmpty)
            {
                return null;
            }

            return new ToolProblem("SY-TRUST", string.Join("; ", _gateFailures));
        }

        // 0006 R-023: pre-mark a resolved dll path as a signature-trusted analyzer (a
        // null reason). Used by RecordInjectTrustedAnalyzers for the profile-mode
        // inject copies. The `_candidates` entry stays absent so DescribeUntrusted
        // keeps its fallback rendering for paths outside the inject that look similar.
        // `recordedHash` is the snapshot's SHA-256 (lowercase hex); IsTrustedAnalyzer
        // re-reads the bytes and only returns true when they still match.
        internal void RecordTrustedLocation(string resolvedPath, string recordedHash)
        {
            _reasons[resolvedPath] = null;
            _trustedHashes[resolvedPath] = recordedHash;
        }

        // True only for a dll path that was evaluated as a Microsoft author-signed
        // package's byte-identical analyzer. Round 8 (maintainer 2026-10-17): for
        // an inject-trusted path the cache re-reads the file's bytes and compares
        // against the snapshot hash; a path whose bytes do not match (a swap or
        // drop between the snapshot and the scan) is NOT trusted any more.
        public bool IsTrustedAnalyzer(string normalizedPath)
        {
            if (PathHelper.ResolveFinal(normalizedPath) is not { } resolved)
            {
                return false;
            }

            if (!_reasons.TryGetValue(resolved, out string? reason) || reason is not null)
            {
                return false;
            }

            // The signature-verified path: a Microsoft-signed package whose dll is
            // byte-identical to the nupkg entry. No snapshot to verify against
            // (the dll hash already matched the package entry during the verify
            // step above).
            if (!_trustedHashes.TryGetValue(resolved, out string? recorded) || recorded is null)
            {
                return true;
            }

            string observed = _observedHashes.GetOrAdd(resolved, static path => ComputeObservedHash(path));
            return !string.IsNullOrEmpty(observed)
                && string.Equals(observed, recorded, StringComparison.OrdinalIgnoreCase);
        }

        // Reads the file at `resolvedPath` and returns the SHA-256 (lowercase hex),
        // or null on any read failure (missing, locked, not a regular file). The
        // call site treats null as "untrusted" - the path is no longer a match for
        // the snapshot hash.
        private static string ComputeObservedHash(string resolvedPath)
        {
            try
            {
                using FileStream stream = File.OpenRead(resolvedPath);
                return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }
            catch (IOException)
            {
                return string.Empty;
            }
            catch (UnauthorizedAccessException)
            {
                return string.Empty;
            }
            catch (NotSupportedException)
            {
                return string.Empty;
            }
        }

        // The untrusted-analyzer text for the SY-SUPPRESS message: the path relative to
        // the packages root plus the package (id/version) and the refusal reason.
        // `fallback` (the pre-existing rendering) is returned for a path this cache did
        // not evaluate.
        public string DescribeUntrusted(string normalizedPath, string fallback)
        {
            if (PathHelper.ResolveFinal(normalizedPath) is not { } resolved)
            {
                return fallback;
            }

            if (!_reasons.TryGetValue(resolved, out string? reason)
                || reason is null
                || !_candidates.TryGetValue(resolved, out Candidate? candidate))
            {
                return fallback;
            }

            return $"{RenderRelativeToPackagesRoot(resolved)} (package {candidate.Id} {candidate.Version}: {reason})";
        }

        private string RenderRelativeToPackagesRoot(string resolved)
        {
            if (PathHelper.ResolveFinal(_trust.PackagesRoot) is not { Length: > 0 } packagesRoot)
            {
                return resolved;
            }

            return TrustRoots.RelativeToRoot(resolved, packagesRoot);
        }
    }
}
