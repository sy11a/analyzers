using System.Globalization;
using System.Reflection;

namespace Sy11a.Lint.Report;

// The policy package closure the inject loads in profile mode (R-023). Five
// packages, their exact versions and the expected SHA-256 of every file the
// inject will load (every file under each third-party package's analyzers/
// folder; the six Sy11a.Analyzers analyzers/dotnet/cs files; and the
// buildTransitive folder under Sy11a.Analyzers - the globalconfigs, banned
// lists, props/targets, plus the generated Sy11a.Analyzers.Generated.props).
// Scope 2 adds a second list of sixteen exact (package, version) pairs the
// gate trusts by location (xunit.analyzers, microsoft.codeanalysis.analyzers
// and modelcontextprotocol.core appear with two versions each and
// microsoft.net.illink.tasks with six; the five policy packages never
// appear here); their analyzers/ and build*/ trees are listed in the file
// entries
// under the trusted key "<id>/<version>" so the same hashes dictionary
// carries them. The closure is embedded at build time from
// Directory.Packages.props + the solution's restored DLLs (see
// src/Sy11a.Lint/Sy11a.Lint.csproj) so the runtime cannot rely on values
// a build file recorded. The values are read in C# from the embedded
// resource Sy11a.Lint.policy-closure.txt, one resource line per item,
// so the build-time target writes a flat text file instead of cramming
// every hash into one AssemblyMetadata value.
//
// Line format: "package <id> <version>" for the five policy package/
// version, "trusted <id> <version>" for each scope-2 trusted pair, and
// "<tag> <id> <path> <hash>" for the file entries. <tag> is "dll" (an
// analyzer file under a package's analyzers/ folder), "file" (a
// buildTransitive file), or "msbuild" (a file under one of a package's
// build/, buildTransitive/, buildMultiTargeting/ or buildCrossTargeting/
// folders; an msbuild line is listed and hashed but otherwise inert - it
// adds to neither the per-tag dll/file bookkeeping nor the cross-line id
// reference set, so profile mode stays untouched). <id> is the NuGet id
// for a file under one of the five policy packages, or "<id>/<version>"
// (the trusted key) for a file under a scope-2 trusted pair; a
// trusted-key id only allows "dll" or "msbuild" tag lines. <path> is
// the package-relative path (uses '/' so the line parses on every OS;
// an msbuild path must start with "build" and contain a '/', so it
// lies under one of those folders), and <hash> is the SHA-256 written
// by MSBuild's GetFileHash task as UPPER-case hex and lower-cased here
// so the dictionary stores the lowercase form. The key under which
// the file is stored in the dictionary is "<tag> <id> <path>" so a
// same-named file under analyzers/ vs buildTransitive/ (or under
// different package ids) never collides.
internal sealed class PolicyClosure
{
    public IReadOnlyList<PolicyPackage> Packages { get; }

    public IReadOnlyList<PolicyPackage> TrustedPackages { get; }

    public IReadOnlyDictionary<string, string> ExpectedHashes { get; }

    private PolicyClosure(
        IReadOnlyList<PolicyPackage> packages,
        IReadOnlyList<PolicyPackage> trustedPackages,
        IReadOnlyDictionary<string, string> expectedHashes)
    {
        Packages = packages;
        TrustedPackages = trustedPackages;
        ExpectedHashes = expectedHashes;
    }

    // Reads Sy11a.Lint.policy-closure.txt from the assembly's embedded
    // resources. Null when the resource is missing (a hand-edited build
    // that did not run the closure target). The resource is one line per
    // item; an unknown tag, a wrong field count, a non-64-hex hash, a
    // duplicate key, an unknown package-version line, a missing or
    // duplicate package id, a package with no 'dll' entry, a 'dll'/'file'
    // line naming an id with no package line, a sy11a.analyzers version
    // that does not match the embedded Sy11aPackageVersion, a duplicate
    // or policy-id trusted line, a trusted key with no trusted line, a
    // 'file' line under a trusted key, or a trusted pair with no 'dll'
    // entry is a SY-MANIFEST failure (the caller emits the problem and
    // the run exits 2). Per-line failures carry a line number;
    // cross-line failures do not.
    public static PolicyClosure? ReadFromAssembly(Assembly assembly)
    {
        using Stream? stream = assembly.GetManifestResourceStream("Sy11a.Lint.policy-closure.txt");
        if (stream is null)
        {
            return null;
        }

        using StreamReader reader = new(stream);
        return Parse(reader, AuditedSdk.PackageVersion);
    }

    // Per review 1: parses the embedded file. The text file has the same
    // syntax the build target writes; this is the only consumer. After
    // reading every line, the cross-line invariants (the five package
    // ids are exactly the expected set, each with at least one 'dll'
    // entry; the sy11a.analyzers version equals expectedSy11aVersion;
    // every 'dll'/'file' line names an id that has a package line; each
    // scope-2 trusted pair is unique, never one of the five policy ids,
    // and carries at least one 'dll' entry; every trusted key referenced
    // by a file line matches some trusted line) are checked at the end
    // of the file, where no line number applies.
    internal static PolicyClosure? Parse(TextReader reader, string expectedSy11aVersion)
    {
        List<PolicyPackage> packages = [];
        List<PolicyPackage> trusted = [];
        Dictionary<string, string> hashes = [with(StringComparer.Ordinal)];
        HashSet<string> idsWithDllEntries = [with(StringComparer.Ordinal)];
        HashSet<string> idsReferencedByFileLines = [with(StringComparer.Ordinal)];
        HashSet<string> trustedKeysReferenced = [with(StringComparer.Ordinal)];
        HashSet<string> trustedKeysWithDll = [with(StringComparer.Ordinal)];
        string? line;
        int lineNumber = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (line.Length is 0)
            {
                continue;
            }

            if (line.StartsWith("package ", StringComparison.Ordinal))
            {
                ParsePackageLine(line, lineNumber, packages);
                continue;
            }

            if (line.StartsWith("trusted ", StringComparison.Ordinal))
            {
                ParseTrustedLine(line, lineNumber, trusted);
                continue;
            }

            ParseFileLine(
                line,
                lineNumber,
                hashes,
                idsWithDllEntries,
                idsReferencedByFileLines,
                trustedKeysReferenced,
                trustedKeysWithDll);
        }

        ValidateClosure(
            packages,
            trusted,
            hashes,
            idsWithDllEntries,
            idsReferencedByFileLines,
            trustedKeysReferenced,
            trustedKeysWithDll,
            expectedSy11aVersion);

        return new PolicyClosure(packages, trusted, hashes);
    }

    // "package <id> <version>". Adds the package to the list on
    // success, throws on a bad line.
    private static void ParsePackageLine(string line, int lineNumber, List<PolicyPackage> packages)
    {
        string[] parts = line.Split(' ', 3, StringSplitOptions.None);
        if (parts.Length is not 3 || parts[1].Length is 0 || parts[2].Length is 0)
        {
            Malformed(lineNumber, "package line must be 'package <id> <version>'");
        }

        packages.Add(new PolicyPackage(parts[1], parts[2]));
    }

    // "trusted <id> <version>". Adds the pair to the scope-2
    // trusted list on success, throws on a bad line. The trusted
    // key the file entries reference is "<id>/<version>", built
    // at validation time.
    private static void ParseTrustedLine(string line, int lineNumber, List<PolicyPackage> trusted)
    {
        string[] parts = line.Split(' ', 3, StringSplitOptions.None);
        if (parts.Length is not 3 || parts[1].Length is 0 || parts[2].Length is 0)
        {
            Malformed(lineNumber, "trusted line must be 'trusted <id> <version>'");
        }

        trusted.Add(new PolicyPackage(parts[1], parts[2]));
    }

    // "<tag> <id> <path> <hash>": 4 space-separated fields. The
    // <path> uses '/' but no space, so Split(' ', 4) gives the
    // four parts. A 3-part or 5-part line is a malformed entry.
    // <id> is a NuGet id when it has no '/', or a trusted key
    // "<id>/<version>" when it does; a trusted-key id only allows
    // 'dll' or 'msbuild' tag lines and its bookkeeping goes to
    // trustedKeysReferenced (and, for 'dll', trustedKeysWithDll)
    // instead of the policy-package dllIds/fileLineIds sets.
    private static void ParseFileLine(
        string line,
        int lineNumber,
        Dictionary<string, string> hashes,
        HashSet<string> dllIds,
        HashSet<string> fileLineIds,
        HashSet<string> trustedKeysReferenced,
        HashSet<string> trustedKeysWithDll)
    {
        string[] entry = line.Split(' ', 4, StringSplitOptions.None);
        if (entry.Length is not 4)
        {
            Malformed(lineNumber, "file line must be '<tag> <id> <path> <hash>' (four space-separated fields)");
        }

        string tag = entry[0];
        string id = entry[1];
        string relativePath = entry[2].Replace('\\', '/');
        string hash = entry[3].ToLowerInvariant();

        ValidateTagAndPath(tag, relativePath, lineNumber);

        if (id.Length is 0 || relativePath.Length is 0)
        {
            Malformed(lineNumber, "id and path must be non-empty");
        }

        if (!IsLowerHex64(hash))
        {
            Malformed(lineNumber, $"hash '{hash}' is not 64 lowercase hex characters");
        }

        bool isTrustedKey = id.Contains('/', StringComparison.Ordinal);
        if (isTrustedKey && tag is not ("dll" or "msbuild"))
        {
            Malformed(lineNumber, $"a trusted key '{id}' allows only 'dll' or 'msbuild' lines");
        }

        string key = $"{tag} {id} {relativePath}";
        // Per review 4: a duplicate key on disk is a SY-TRUST
        // (Ordinal). The runtime embeds the same set both at
        // compile time and on disk; a duplicate means the build
        // target emitted two lines for the same file (a bug we want
        // to catch) or the file was hand-edited. Either way, fail
        // closed.
        if (hashes.TryAdd(key, hash))
        {
            RecordKeyOwner(tag, id, isTrustedKey, dllIds, fileLineIds, trustedKeysReferenced, trustedKeysWithDll);
            return;
        }

        Malformed(lineNumber, $"duplicate key '{key}' (ordinal)");
    }

    // Records the bookkeeping for whichever owner a freshly added hash key belongs to.
    private static void RecordKeyOwner(
        string tag,
        string id,
        bool isTrustedKey,
        HashSet<string> dllIds,
        HashSet<string> fileLineIds,
        HashSet<string> trustedKeysReferenced,
        HashSet<string> trustedKeysWithDll)
    {
        if (!isTrustedKey)
        {
            if (tag is "dll")
            {
                _ = dllIds.Add(id);
            }
            if (tag is not "msbuild")
            {
                _ = fileLineIds.Add(id);
            }
            return;
        }

        _ = trustedKeysReferenced.Add(id);
        if (tag is not "dll")
        {
            return;
        }

        _ = trustedKeysWithDll.Add(id);
    }

    // Rejects unknown file-line tags and, for an 'msbuild' tag, a path
    // that does not live under one of the package's build/,
    // buildTransitive/, buildMultiTargeting/ or buildCrossTargeting/
    // folders. The other two tags only require the tag itself to be one
    // of the three known values.
    private static void ValidateTagAndPath(string tag, string relativePath, int lineNumber)
    {
        if (tag is not ("dll" or "file" or "msbuild"))
        {
            Malformed(lineNumber, $"unknown tag '{tag}' (expected 'dll', 'file' or 'msbuild')");
        }

        if (tag is not "msbuild")
        {
            return;
        }

        if (relativePath.StartsWith("build", StringComparison.OrdinalIgnoreCase)
            && relativePath.Contains('/', StringComparison.Ordinal))
        {
            return;
        }

        Malformed(lineNumber, $"msbuild path '{relativePath}' must lie under a build*/ folder");
    }

    // The five package ids the closure is required to carry, each exactly
    // once. The names are case-folded to lowercase by the build target,
    // so an Ordinal comparison is enough.
    private static readonly IReadOnlySet<string> _expectedPackageIds =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "sy11a.analyzers",
            "meziantou.analyzer",
            "microsoft.visualstudio.threading.analyzers",
            "roslynator.analyzers",
            "microsoft.codeanalysis.bannedapianalyzers",
        };

    // End-of-file invariants: the five expected package ids, each once;
    // each one carries at least one 'dll' entry; every 'dll'/'file' line
    // names an id that has a package line; the sy11a.analyzers version is
    // ordinal-equal to expectedSy11aVersion; the buildTransitive generated
    // props key is present; each scope-2 trusted pair is unique, is never
    // one of the five policy ids, has at least one 'dll' entry, and
    // every trusted key a file line references matches some trusted line.
    // The generated-props key is guarded here because the build target
    // emits it as a literal line item (Sy11a.Lint.csproj) and the runtime
    // sees it even when every other buildTransitive entry is missing. An
    // empty buildTransitive list is caught earlier by the SY-MANIFEST
    // Error in Sy11a.Lint.csproj; the guard here catches a hand-edited or
    // old-format resource that lost the literal line. A failure here
    // means the resource is structurally wrong; there is no line number
    // because the cause spans multiple lines.
    private static void ValidateClosure(
        List<PolicyPackage> packages,
        List<PolicyPackage> trusted,
        IReadOnlyDictionary<string, string> hashes,
        HashSet<string> dllIds,
        HashSet<string> fileLineIds,
        HashSet<string> trustedKeysReferenced,
        HashSet<string> trustedKeysWithDll,
        string expectedSy11aVersion)
    {
        Dictionary<string, int> idCounts = BuildIdCountsAndCheckSy11aVersion(packages, expectedSy11aVersion);
        EnsureExactlyExpectedPackageIds(idCounts);
        EnsureEachExpectedPackageHasDllEntry(idCounts, dllIds);
        EnsureEachFileLineReferencesKnownPackage(idCounts, fileLineIds);
        EnsureGeneratedPropsEntryPresent(hashes);
        EnsureTrustedPackagesValid(trusted, trustedKeysReferenced, trustedKeysWithDll);
    }

    private static Dictionary<string, int> BuildIdCountsAndCheckSy11aVersion(
        List<PolicyPackage> packages,
        string expectedSy11aVersion)
    {
        Dictionary<string, int> idCounts = [with(StringComparer.Ordinal)];
        foreach (PolicyPackage package in packages)
        {
            idCounts[package.Id] = idCounts.GetValueOrDefault(package.Id) + 1;
            if (string.Equals(package.Id, "sy11a.analyzers", StringComparison.Ordinal)
                && !string.Equals(package.Version, expectedSy11aVersion, StringComparison.Ordinal))
            {
                EndOfFileMalformed(
                    $"sy11a.analyzers version '{package.Version}' does not match the embedded Sy11aPackageVersion '{expectedSy11aVersion}'");
            }
        }

        return idCounts;
    }

    private static void EnsureExactlyExpectedPackageIds(Dictionary<string, int> idCounts)
    {
        foreach (KeyValuePair<string, int> entry in idCounts)
        {
            if (entry.Value > 1)
            {
                EndOfFileMalformed($"duplicate package id '{entry.Key}'");
            }
        }

        foreach (string expected in _expectedPackageIds)
        {
            if (!idCounts.ContainsKey(expected))
            {
                EndOfFileMalformed($"missing package id '{expected}'");
            }
        }

        foreach (string id in idCounts.Keys)
        {
            if (!_expectedPackageIds.Contains(id))
            {
                EndOfFileMalformed($"unexpected package id '{id}'");
            }
        }
    }

    private static void EnsureEachExpectedPackageHasDllEntry(
        Dictionary<string, int> idCounts,
        HashSet<string> dllIds)
    {
        foreach (string expected in _expectedPackageIds)
        {
            if (idCounts.ContainsKey(expected) && !dllIds.Contains(expected))
            {
                EndOfFileMalformed($"package '{expected}' has no 'dll' entry");
            }
        }
    }

    private static void EnsureEachFileLineReferencesKnownPackage(
        Dictionary<string, int> idCounts,
        HashSet<string> fileLineIds)
    {
        foreach (string id in fileLineIds)
        {
            if (!idCounts.ContainsKey(id))
            {
                EndOfFileMalformed($"'dll'/'file' line names id '{id}' which has no package line");
            }
        }
    }

    private static void EnsureGeneratedPropsEntryPresent(IReadOnlyDictionary<string, string> hashes)
    {
        const string generatedPropsKey = "file sy11a.analyzers buildTransitive/Sy11a.Analyzers.Generated.props";
        if (hashes.ContainsKey(generatedPropsKey))
        {
            return;
        }

        // The generated-props key is produced by the build target as a literal
        // closure line (see Sy11a.Lint.csproj), so a runtime missing key
        // here means a hand-edited or old-format resource dropped it, not
        // an empty buildTransitive list (that case is caught by the
        // SY-MANIFEST Error in Sy11a.Lint.csproj before the resource is
        // embedded).
        throw new InvalidOperationException(
            $"sy11a-lint: policy-closure.txt: missing the generated props entry '{generatedPropsKey}'");
    }

    // End-of-file invariants for the scope-2 trusted list: each (id,
    // version) is unique; no trusted id is one of the five policy ids;
    // every trusted key a file line referenced resolves to some trusted
    // pair; every trusted pair carries at least one 'dll' entry.
    private static void EnsureTrustedPackagesValid(
        List<PolicyPackage> trusted,
        HashSet<string> trustedKeysReferenced,
        HashSet<string> trustedKeysWithDll)
    {
        EnsureNoDuplicateTrustedPackages(trusted);
        EnsureTrustedIdIsNotPolicyId(trusted);
        EnsureReferencedTrustedKeyExists(trusted, trustedKeysReferenced);
        EnsureTrustedPackageHasDllEntry(trusted, trustedKeysWithDll);
    }

    private static void EnsureNoDuplicateTrustedPackages(List<PolicyPackage> trusted)
    {
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (PolicyPackage package in trusted)
        {
            string pair = $"{package.Id} {package.Version}";
            if (!seen.Add(pair))
            {
                EndOfFileMalformed($"duplicate trusted package '{pair}'");
            }
        }
    }

    private static void EnsureTrustedIdIsNotPolicyId(List<PolicyPackage> trusted)
    {
        foreach (PolicyPackage package in trusted)
        {
            if (_expectedPackageIds.Contains(package.Id))
            {
                EndOfFileMalformed($"trusted package '{package.Id}' is a policy package");
            }
        }
    }

    private static void EnsureReferencedTrustedKeyExists(
        List<PolicyPackage> trusted,
        HashSet<string> trustedKeysReferenced)
    {
        HashSet<string> trustedKeys = [with(StringComparer.Ordinal)];
        foreach (PolicyPackage package in trusted)
        {
            _ = trustedKeys.Add($"{package.Id}/{package.Version}");
        }

        foreach (string key in trustedKeysReferenced)
        {
            if (!trustedKeys.Contains(key))
            {
                EndOfFileMalformed($"trusted key '{key}' has no trusted line");
            }
        }
    }

    private static void EnsureTrustedPackageHasDllEntry(
        List<PolicyPackage> trusted,
        HashSet<string> trustedKeysWithDll)
    {
        foreach (PolicyPackage package in trusted)
        {
            string key = $"{package.Id}/{package.Version}";
            if (!trustedKeysWithDll.Contains(key))
            {
                EndOfFileMalformed($"trusted package '{package.Id} {package.Version}' has no 'dll' entry");
            }
        }
    }

    private static void Malformed(int lineNumber, string reason)
        => throw new InvalidOperationException($"sy11a-lint: policy-closure.txt:{lineNumber.ToString(CultureInfo.InvariantCulture)}: {reason}");

    private static void EndOfFileMalformed(string reason)
        => throw new InvalidOperationException($"sy11a-lint: policy-closure.txt: {reason}");

    private static bool IsLowerHex64(string value)
    {
        if (value.Length is not 64)
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            bool isDigit = c is >= '0' and <= '9';
            bool isLowerHex = c is >= 'a' and <= 'f';
            if (!isDigit && !isLowerHex)
            {
                return false;
            }
        }

        return true;
    }
}
