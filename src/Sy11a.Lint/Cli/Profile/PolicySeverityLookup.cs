using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// 0006 step 2 round 11 (ruling 2026-10-17, "findings never stop the build"):
// the profile report's `level` for an analyzer finding is the POLICY's
// severity (the verified original's), not the demoted build level (warning,
// after InjectFileWriter demoted every `error` to `warning` so csc on a
// referenced project does not fail on an unchanged file). The lookup reads
// the two verified-original globalconfigs (production +
// Sy11a.Analyzers.TestProjects.globalconfig) from disk and returns a
// per-finding severity: TestProjects's explicit line wins for a finding in a
// test project (IsTestProject, IsTestingPlatformApplication, or a non-empty
// Sy11aTestTier), else the production file's explicit line, else the bulk
// `dotnet_analyzer_diagnostic.severity` value, else the build level. Compiler
// / build / tool ids (CS, MSB, NETSDK, NU, AD0001, CS8032, CS9057, CS8784,
// CS8785) keep the build level; so does any error from a non-analyzer source
// (the gate is judging analyzer findings here). Pure aside from the file
// reads: the Build method only consults the verified originals whose SHA-256
// still equals the snapshot's recorded hash (the same
// InjectPolicy.VerifiedFiles / GetObservedHash mechanism the trust code uses).
// A main file that is missing or whose bytes changed since the snapshot is
// rejected outright - the Build method returns null and the profile report
// keeps the build's level for every finding (the lookup's "no-lookup" branch).
// A TestProjects file that is missing or whose bytes changed only drops the
// test-projects layer; the main file's view is still applied to every finding.
//
// 0006 step 4 plan item 16 (report severities): the lookup also receives the
// profile's id -> lower-case severity map (ProfileGuard.Severities on the
// guard-checked text). The profile layer sits at level 150, above the main
// policy (100) and below the test-project policy (200). The on-disk overlay
// is DEMOTED (error -> warning), so the lookup must use the profile's
// ORIGINAL severities from the checked text. Order in ForFinding: the
// test-project explicit line still wins (the test-project policy sits
// highest), otherwise the profile's value for the id (level 150), otherwise
// the main explicit line, the main bulk, and the build level.
internal sealed class PolicySeverityLookup
{
    // One section-less globalconfig file's parsed view: the explicit
    // `dotnet_diagnostic.<ID>.severity` entries (with the case-respecting
    // severities: error, warning, etc, as the original wrote them) and the
    // optional `dotnet_analyzer_diagnostic.severity` line (the bulk key).
    internal sealed record ParsedConfigFile(IReadOnlyDictionary<string, string> Explicit, string BulkSeverity);

    private static bool IsCsId(string s) =>
        s.Length >= 3 && s[0] is 'C' && s[1] is 'S' && AllDigits(s, 2);

    private static bool AllDigits(string s, int from) =>
        from == s.Length || (char.IsDigit(s[from]) && AllDigits(s, from + 1));

    // The compiler / build / tool ids that are NOT analyzer findings and
    // therefore keep the build level. Per ruling 2026-10-17: CS, MSB,
    // NETSDK, NU, AD0001, CS8032, CS9057, CS8784, CS8785. The check is
    // case-insensitive and applies the same prefix-match rule the
    // build-diagnostic check uses (digits after the prefix).
    private static readonly string[] _buildPrefixes =
    [
        "CS", "MSB", "NETSDK", "NU", "AD", "CS8032", "CS9057", "CS8784", "CS8785",
    ];

    private static readonly string[] _testProjectKeys =
    [
        "IsTestProject",
        "IsTestingPlatformApplication",
        "Sy11aTestTier",
    ];

    private readonly ParsedConfigFile _main;
    private readonly ParsedConfigFile? _testProjects;
    private readonly IReadOnlyDictionary<string, bool> _isTestProject;
    private readonly IReadOnlyDictionary<string, string>? _profileSeverities;

    // The verified originals the snapshot took; the values reach the caller
    // through these properties so the trust inputs and the lookup agree on
    // the exact path that was parsed.
    internal string MainConfigPath { get; }
    internal string? TestProjectsConfigPath { get; }

    private PolicySeverityLookup(
        string mainPath,
        string? testProjectsPath,
        ParsedConfigFile main,
        ParsedConfigFile? testProjects,
        IReadOnlyDictionary<string, bool> isTestProject,
        IReadOnlyDictionary<string, string>? profileSeverities)
    {
        MainConfigPath = mainPath;
        TestProjectsConfigPath = testProjectsPath;
        _main = main;
        _testProjects = testProjects;
        _isTestProject = isTestProject;
        _profileSeverities = profileSeverities;
    }

    // Builds the lookup from the verified originals the snapshot hashed
    // (InjectPolicy.VerifiedFiles) and the build evidence's per-project test
    // status. The inject is the source of truth: the recorded hash for each
    // verified original is what InjectTrustPolicy.Build computed when it called
    // InjectPolicy.Snapshot, and GetObservedHash re-reads the file's bytes
    // NOW. A main file that is missing from VerifiedFiles (the snapshot
    // could not hash it - the writer's SY-MANIFEST would already have fired,
    // so this is a fail-closed branch) or whose current hash differs from
    // the recorded one (a file the build swapped or dropped between
    // snapshot and scan) returns null - the lookup cannot be built, and the
    // profile report keeps the build's level for every finding. A
    // TestProjects file that fails the same check just drops the
    // test-projects layer; the main file's view is still applied.
    //
    // 0006 step 4 plan item 16 (report severities): `profileSeverities` is
    // the profile's id -> lower-case severity map (ProfileGuard.Severities
    // on the guard-checked text). null when gate.json names no profile -
    // the lookup uses the main / test-project / bulk / build-level order
    // as before.
    public static PolicySeverityLookup? Build(
        InjectPolicy inject,
        Sy11a.Gate.BuildEvidence evidence,
        IReadOnlyDictionary<string, string>? profileSeverities = null)
    {
        (string mainPath, string? testProjectsPath) = FindVerifiedOriginals(inject);

        if (!TryVerifyAndParse(inject, mainPath, out ParsedConfigFile? mainOrNull))
        {
            return null;
        }

        ParsedConfigFile main = mainOrNull!;
        ParsedConfigFile? testProjects = null;
        if (testProjectsPath is not null && TryVerifyAndParse(inject, testProjectsPath, out ParsedConfigFile? parsed))
        {
            testProjects = parsed;
        }

        return new PolicySeverityLookup(
            mainPath,
            testProjectsPath,
            main,
            testProjects,
            BuildTestProjectMap(evidence),
            profileSeverities);
    }

    // Look at the sy11a.analyzers package's verified buildTransitive file
    // list; only it ships these two configs. The inject resolver already
    // hash-verified the entries, so the trusted file names are exactly
    // what the BuildTransitiveFiles list contains.
    private static (string Main, string? TestProjects) FindVerifiedOriginals(InjectPolicy inject)
    {
        string? main = null;
        string? testProjects = null;
        foreach (ResolvedPackage pkg in inject.Packages)
        {
            if (!string.Equals(pkg.Package.Id, "sy11a.analyzers", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (string file in pkg.BuildTransitiveFiles)
            {
                string name = Path.GetFileName(file);
                if (string.Equals(name, "Sy11a.Analyzers.globalconfig", StringComparison.OrdinalIgnoreCase) && main is null)
                {
                    main = file;
                }
                else if (string.Equals(name, "Sy11a.Analyzers.TestProjects.globalconfig", StringComparison.OrdinalIgnoreCase) && testProjects is null)
                {
                    testProjects = file;
                }
            }
        }

        return (main ?? string.Empty, testProjects);
    }

    // The trust gate the lookup applies to every verified original: the
    // file must still hash to what InjectPolicy.Snapshot recorded (same
    // scheme the bypass-scan exemption uses for the gate's own files and
    // for the demoted copies). Missing from VerifiedFiles means the
    // snapshot could not read the file; the trust decision is fail-closed.
    // Hash mismatch means the file's bytes changed since the snapshot; same
    // fail-closed decision. A parse failure returns null too - the file's
    // text is untrustworthy on top of the hash check.
    private static bool TryVerifyAndParse(InjectPolicy inject, string path, out ParsedConfigFile? parsed)
    {
        parsed = null;
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        if (PathHelper.ResolveFinal(path) is not { Length: > 0 } resolved)
        {
            return false;
        }

        if (TrustRoots.RecordedHash(inject.VerifiedFiles, resolved) is not { } recorded)
        {
            return false;
        }

        string? current = inject.GetObservedHash(resolved);
        if (current is null || !string.Equals(current, recorded, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        parsed = TryParse(resolved);
        return parsed is not null;
    }

    private static IReadOnlyDictionary<string, bool> BuildTestProjectMap(Sy11a.Gate.BuildEvidence evidence)
    {
        Dictionary<string, bool> map = [with(StringComparer.Ordinal)];
        foreach (Sy11a.Gate.BuildEvidenceProject project in evidence.Projects)
        {
            string name = Path.GetFileNameWithoutExtension(project.ProjectPath);
            map[name] = IsTestProject(project);
        }
        return map;
    }

    private static bool IsTestProject(Sy11a.Gate.BuildEvidenceProject project)
    {
        foreach (string key in _testProjectKeys)
        {
            if (!project.Properties.TryGetValue(key, out string? value))
            {
                continue;
            }

            // #1246 ruling 3: the tier is read trimmed, as the package reads
            // it (`$(Sy11aTestTier.Trim())`); the flags pick the lenient test
            // severities, so they are matched untrimmed, as MSBuild's
            // `'$(IsTestProject)' == 'true'` matches them.
            if (key is "Sy11aTestTier"
                ? value.Trim().Length > 0
                : string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // Pure parse: reads a globalconfig file's section-less part, returns
    // one map of `dotnet_diagnostic.<ID>.severity` -> the raw value the
    // file wrote (e.g. "error", "none", "warning"), and the bulk
    // `dotnet_analyzer_diagnostic.severity` value if the line is present.
    // Lines outside the section-less part (in a [section]) are ignored:
    // Roslyn applies section entries on top of section-less ones, but the
    // lookup only needs section-less values. A read or parse failure
    // returns null; the caller's Build wraps null in the rejected
    // "no-lookup" branch.
    internal static ParsedConfigFile? TryParse(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            string[] lines = File.ReadAllLines(path);
            Dictionary<string, string> explicitMap = [with(StringComparer.OrdinalIgnoreCase)];
            string? bulk = null;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length is 0 || line[0] is '#' or ';')
                {
                    continue;
                }

                if (line[0] is '[')
                {
                    break;
                }

                int equals = line.IndexOf('=', StringComparison.Ordinal);
                if (equals <= 0)
                {
                    continue;
                }

                string key = line[..equals].TrimEnd();
                string value = line[(equals + 1)..].Trim();
                if (key.StartsWith("dotnet_diagnostic.", StringComparison.OrdinalIgnoreCase)
                    && key.EndsWith(".severity", StringComparison.OrdinalIgnoreCase)
                    && value.Length > 0)
                {
                    int idStart = "dotnet_diagnostic.".Length;
                    int idLen = key.Length - idStart - ".severity".Length;
                    if (idLen > 0)
                    {
                        string id = key.Substring(idStart, idLen);
                        explicitMap[id] = value;
                    }
                }
                else if (string.Equals(key, "dotnet_analyzer_diagnostic.severity", StringComparison.OrdinalIgnoreCase)
                    && value.Length > 0)
                {
                    bulk = value;
                }
            }

            return new ParsedConfigFile(explicitMap, bulk ?? string.Empty);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // The lookup itself: the rule per ruling 2026-10-17 (item 5):
    //   1. compiler / build / tool ids (CS*, MSB*, NETSDK*, NU*, AD*, CS8032,
    //      CS9057, CS8784, CS8785) keep the BUILD level. The build
    //      already reported them; the policy never sets them.
    //   2. if any of the finding's projects is a test project, the
    //      TestProjects file's explicit line wins.
    //   3. else: 0006 step 4 plan item 16, the profile layer at level 150.
    //      When the profile has a line for the id, return the profile's
    //      value (the overlay on disk is DEMOTED, so the value comes from
    //      the profile's original severities the checked text carried).
    //   4. else: the production file's explicit line wins.
    //   5. else: the bulk `dotnet_analyzer_diagnostic.severity` value.
    //   6. else: the BUILD level.
    // The "explicit line wins" check uses the key as the original wrote it;
    // the comparison is case-insensitive. The id is normalised to the
    // common Roslyn shape (upper-case) before lookup.
    public string ForFinding(string ruleId, IReadOnlyList<string> projects, string buildLevel)
    {
        if (string.IsNullOrEmpty(ruleId))
        {
            return buildLevel;
        }

        if (IsBuildDiagnosticId(ruleId))
        {
            return buildLevel;
        }

        bool test = false;
        foreach (string project in projects)
        {
            if (_isTestProject.TryGetValue(project, out bool isTest) && isTest)
            {
                test = true;
                break;
            }
        }

        // Test projects: TestProjects file's explicit line first (the
        // test-project policy sits highest, level 200), then the profile
        // layer (level 150), then the production file's explicit line,
        // then the production bulk, then the build level.
        if (test && _testProjects is not null
            && _testProjects.Explicit.TryGetValue(ruleId, out string? tpSeverity))
        {
            return tpSeverity;
        }

        // 0006 step 4 plan item 16: profile layer (level 150) above the
        // production file (level 100). The on-disk overlay is demoted so
        // the value comes from the checked text, not the file.
        if (_profileSeverities is not null
            && _profileSeverities.TryGetValue(ruleId, out string? profileSeverity))
        {
            return profileSeverity;
        }

        if (_main.Explicit.TryGetValue(ruleId, out string? mainSeverity))
        {
            return mainSeverity;
        }

        if (!string.IsNullOrEmpty(_main.BulkSeverity))
        {
            return _main.BulkSeverity;
        }

        return buildLevel;
    }

    // The build-diagnostic prefixes the lookup keeps at the build level.
    // Per ruling: CS, MSB, NETSDK, NU, AD0001, plus the explicit CS8032,
    // CS9057, CS8784, CS8785.
    private static bool IsBuildDiagnosticId(string ruleId)
    {
        if (IsCsId(ruleId))
        {
            return true;
        }

        foreach (string prefix in _buildPrefixes)
        {
            if (ruleId.Length > prefix.Length
                && ruleId.StartsWith(prefix, StringComparison.Ordinal)
                && char.IsDigit(ruleId[prefix.Length]))
            {
                return true;
            }
        }

        return false;
    }
}
