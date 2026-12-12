using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sy11a.Gate;
using Sy11a.Metrics;

namespace Sy11a.Lint.Report;

// Repository-level policy checks. The trust roots and selfPolicy come from CheckState so the
// per-project decisions use the lint-side values, not anything the build files record.
internal static partial class RepositoryChecks
{
    private const string NoPolicyRuleId = "SY-NOPOLICY";
    private const string PolicyVersionRuleId = "SY-POLICYVERSION";
    private const string VersionOverrideRuleId = "SY-VERSIONOVERRIDE";
    private const string SdkPinRuleId = "SY-SDKPIN";
    private const string SdkRuleId = "SY-SDK";
    private const string TierListRuleId = "SY-TIERLIST";
    private const string TierRoleRuleId = "SY-TIERROLE";
    private const string GeneratedCodeRuleId = "SY-GENERATED";
    private const string Level = "error";

    private const string PackageName = "Sy11a.Analyzers";
    private const string CentralOverrideElement = "CentralPackageVersionOverrideEnabled";
    private const string RepoConfigFileName = "Directory.Packages.props";
    private const string GlobalJsonFileName = "global.json";

    [GeneratedRegex(@"^(\d+)\.(\d+)\.(\d)", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex SdkBandRegex { get; }

    public static void ScanAll(CheckState state,
        IReadOnlyList<CompiledProject> projects,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        BypassFileCache cache = new(state.RepositoryRoot, state.Tracked, state.SelfPolicy, state.ConfigFiles);
        // #1246 ruling 1: the files the projects imported join the scanned set
        // before any scan reads it.
        cache.AddImportedBuildFiles(projects);
        ScanTrustRootMismatch(state, projects, groups);
        ScanSdkBand(state, state.Trust.SdkVersion, projects, groups);
        ScanSdkPin(state, projects, groups);
        ScanRequiredPolicyAnalyzers(state, projects, groups);
        ScanTierBanLists(state, projects, cache, groups);

        foreach (CompiledProject project in projects)
        {
            ScanNoPolicy(state, project, cache, groups);
        }

        ScanPolicyVersion(state, projects, cache, groups);

        foreach (CompiledProject project in projects)
        {
            ScanVersionOverride(state, project, cache, groups);
        }

        foreach (CompiledProject project in projects)
        {
            ScanGeneratedCodeConfig(state, project, groups);
        }
    }

    // A recorded NuGetPackageRoot or NetCoreRoot that differs from the lint-side root is
    // consumer-controlled: every property a project records can be set from Directory.Build
    // .targets after the SDK and package props are imported, so a run that trusted the value
    // would let a build-file line redirect the trust roots. Report SY-BUILDPROP at the
    // project file for each mismatch.
    private static void ScanTrustRootMismatch(CheckState state,
        IReadOnlyList<CompiledProject> projects,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        foreach (CompiledProject project in projects)
        {
            (string Name, string Expected, string Actual)[] mismatches =
                PackageLocation.MismatchedTrustRoots(state.Trust, project);
            foreach ((string name, string expected, string actual) in mismatches)
            {
                string message = $"{name} points elsewhere than the machine's {name.ToLowerInvariant()}"
                    + UntrustedSpellingNote.For([actual], fileName: null);
                string path = project.ProjectPath ?? project.ProjectName;
                BypassScanner.AddFinding(groups, "SY-BUILDPROP", message, state.RepositoryRoot, path, 1, 1, project);
                _ = expected;
            }
        }
    }

    private static void ScanNoPolicy(CheckState state, CompiledProject project,
        BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (PackageLocation.IsPackageApplied(state.Trust, state.RepositoryRoot, state.SelfPolicy, project, state.Inject,
            state.ConfigFiles))
        {
            return;
        }

        if (!ProjectHasRelevantCompileFile(project, cache))
        {
            return;
        }

        string path = project.ProjectPath ?? project.ProjectName;
        string message = $"{UntrustedSpellingNote.Neutralise(project.ProjectName)} does not get the Sy11a.Analyzers policy"
            + BuildFileScanner.PackageDirConfigNote(project);
        BypassScanner.AddFinding(groups, NoPolicyRuleId, message, state.RepositoryRoot, path, 1, 1, project);
    }

    // A compile file is relevant for SY-NOPOLICY unless it is build output, or it sits
    // under the repository root and git reports it as ignored. Everything else counts:
    // tracked files, untracked-but-not-ignored files (a new project an agent has not
    // committed yet must not escape the check), and compile files outside the
    // repository root (e.g. a linked <Compile Include="../../x.cs" />). When git is
    // unavailable or the ignored listing failed, TrackedFiles.IsIgnored fails closed
    // (nothing ignored), so every non-build-output file counts.
    private static bool ProjectHasRelevantCompileFile(CompiledProject project, BypassFileCache cache)
    {
        if (project.CompileFiles.Count is 0)
        {
            return false;
        }

        foreach (string file in project.CompileFiles)
        {
            if (project.IsBuildOutput(file, cache))
            {
                continue;
            }

            if (IsUnderOrEqual(file, cache.RepositoryRoot) && cache.Tracked.IsIgnored(file))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static void ScanPolicyVersion(CheckState state,
        IReadOnlyList<CompiledProject> projects,
        BypassFileCache cache,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        _ = cache;
        // Per M4 review 2 blocker 2 / should-fix 5 / should-fix 7: the only expected
        // version is the lint's own embedded Sy11aPackageVersion (the <Version> in
        // src/Sy11a.Analyzers/Sy11a.Analyzers.csproj at lint build time). Any project
        // that records a different version is SY-POLICYVERSION. The previous tie-break
        // by "most common" was a downgrade risk in --affected mode (a partial run with
        // one old-version project would silently pass); deleted.
        string expected = AuditedSdk.PackageVersion;
        if (string.IsNullOrEmpty(expected))
        {
            // Embedded value is empty: a tool problem (the lint was built without the
            // Sy11aPackageVersion metadata). This is also covered by an Error in
            // Sy11a.Lint.csproj, so this only fires if somebody hand-cleared the value.
            const string message = "sy11a-lint has no embedded Sy11aPackageVersion; the gate's lint and the package must ship at the same version";
            ReportBuilder.AddRunLevelFinding(groups, PolicyVersionRuleId, Level, message, GlobalJsonFileName, 1, 1);
            return;
        }

        foreach (CompiledProject project in projects)
        {
            string? version = PackageLocation.GetProperty(project, PackageLocation.Properties.Version);
            if (string.IsNullOrEmpty(version) || string.Equals(version, expected, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string path = project.ProjectPath ?? project.ProjectName;
            string message = $"{UntrustedSpellingNote.Neutralise(project.ProjectName)} uses Sy11a.Analyzers {UntrustedSpellingNote.Neutralise(version)}; the gate's lint is {expected}, the package is {UntrustedSpellingNote.Neutralise(version)}; use matching versions";
            BypassScanner.AddFinding(groups, PolicyVersionRuleId, message, state.RepositoryRoot, path, 1, 1, project);
        }
    }

    private static void ScanVersionOverride(CheckState state, CompiledProject project,
        BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        EmitOverrideFinding(state, project, cache, groups);
        EmitCentralOverrideFinding(state, project, cache, groups);
    }

    private static void EmitOverrideFinding(CheckState state, CompiledProject project,
        BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (!PackageLocation.HasVersionOverride(project))
        {
            return;
        }

        string version = PackageLocation.GetVersionOverride(project);
        string? expected = PackageLocation.GetProperty(project, PackageLocation.Properties.Version);
        string expectedDisplay = string.IsNullOrEmpty(expected) ? "the recorded version" : expected;
        string message = $"{PackageName} is pinned to {UntrustedSpellingNote.Neutralise(version)} by VersionOverride; the run expects {UntrustedSpellingNote.Neutralise(expectedDisplay)}";

        // #1283 minor 8: one finding per matching element, in every candidate
        // file, so an unchanged earlier match cannot hide a new one on a
        // changed line; the fallback stays as it was. opus-fix-mb34 MC1:
        // each anchor is a line range, the owner element's open line through
        // the line the reader picks the value up on, so a new VersionOverride
        // line or attribute continuation line inside an existing element is
        // inside the range and the changed-line check sees it.
        List<(string File, int StartLine, int StartColumn, int EndLine, int EndColumn)> anchors =
            CollectPackageReferenceVersionOverrideLines(state, project, cache);
        if (anchors.Count > 0)
        {
            foreach ((string file, int startLine, int startColumn, int endLine, int endColumn) in anchors)
            {
                BypassScanner.AddFinding(groups, VersionOverrideRuleId, message, state.RepositoryRoot, file,
                    startLine, startColumn, endLine, endColumn, project);
            }

            return;
        }

        string fallback = project.ProjectPath ?? project.ProjectName;
        BypassScanner.AddFinding(groups, VersionOverrideRuleId, message, state.RepositoryRoot, fallback, 1, 1, project);
    }

    private static void EmitCentralOverrideFinding(CheckState state, CompiledProject project,
        BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        // #1246 ruling 3: a recorded "true" here PRODUCES the finding, so it is
        // matched trimmed (fail closed); "false" below is the SAFE value, so it
        // is matched untrimmed, as MSBuild compares it.
        bool manageCentral = string.Equals(
            PackageLocation.GetProperty(project, PackageLocation.Properties.ManagePackageVersionsCentrally)?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        string? central = PackageLocation.GetProperty(project, PackageLocation.Properties.CentralPackageVersionOverrideEnabled);
        bool overrideEnabled = !string.Equals(central, "false", StringComparison.OrdinalIgnoreCase);

        if (!manageCentral || !overrideEnabled)
        {
            return;
        }

        const string message = "ManagePackageVersionsCentrally=true allows VersionOverride on a PackageReference; set CentralPackageVersionOverrideEnabled=false to lock the central version";

        if (TryFindCentralOverrideLine(state, project, cache, out string file, out int line, out int column))
        {
            BypassScanner.AddFinding(groups, VersionOverrideRuleId, message, state.RepositoryRoot, file, line, column, project);
            return;
        }

        string fallback = FindNearestDirectoryPackagesProps(state.RepositoryRoot, project)
            ?? project.ProjectPath ?? project.ProjectName;
        BypassScanner.AddFinding(groups, VersionOverrideRuleId, message, state.RepositoryRoot, fallback, 1, 1, project);
    }

    private static void ScanSdkBand(CheckState state, string? trustSdkVersion,
        IReadOnlyList<CompiledProject> projects,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string? auditedSdk = string.IsNullOrEmpty(AuditedSdk.Version) ? null : AuditedSdk.Version;
        string? auditedBand = auditedSdk is null ? null : ExtractBand(auditedSdk);
        if (auditedBand is null || auditedSdk is null)
        {
            // If the lint-side audited SDK read at build time is empty or unparseable, that's
            // a tool problem: the lint can't tell if a run is in the wrong band, so exit 2
            // instead of staying silent.
            EmitSdkBandToolProblem(groups);
            return;
        }

        if (CheckTrustSdkVersionMismatch(state, trustSdkVersion, projects, groups))
        {
            return;
        }

        CheckProjectBand(state, projects, auditedSdk, auditedBand, groups);
    }

    // Per M4 review 3 finding 7, plus M4 fix 12 finding 1: when the package is applied,
    // every project that compiled against it must load every required policy analyzer DLL
    // from a trusted path. The earlier run-level rollup allowed one good project to cover
    // every other applied project; the correct shape is per-project, per-DLL. Each
    // missing entry is one SY-NOPOLICY finding at the project file, naming both the
    // project and the DLL, so the operator sees exactly which project is at fault.
    //
    // The check is gated on TrustRoots.Valid: with a broken install the trusted-location
    // check returns false for everything and the existing SY-TRUST problem is the right
    // signal. With no project applying the package, reporting missing policy files would
    // be misleading; the per-project ScanNoPolicy pass already covers SY-NOPOLICY for the
    // "no policy at all" case.
    private static void ScanRequiredPolicyAnalyzers(CheckState state,
        IReadOnlyList<CompiledProject> projects,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (!state.Trust.Valid)
        {
            return;
        }

        foreach (CompiledProject project in projects)
        {
            if (!PackageLocation.IsPackageApplied(state.Trust, state.RepositoryRoot, state.SelfPolicy, project, state.Inject,
                state.ConfigFiles))
            {
                continue;
            }

            foreach (string fileName in _requiredPolicyDlls)
            {
                // Per M4 fix 12 finding 1 (broadened by M4 fix 14 item 2): the source
                // project of a required policy DLL is exempt for its own DLL (it
                // produces it; it does not load it). The exemption is narrowed to
                // --self-policy + the package's own DLLs (the suppressor, the SYT
                // test-gate analyzer of case 0002 and the SYG0001 policy analyzer of
                // case 0001, R-038) + the exact projects that produce
                // them; every other applied project still has to load every required
                // DLL from a trusted path.
                if (ProjectIsSourceOfRequiredDll(state, project, fileName))
                {
                    continue;
                }

                if (ProjectHasTrustedAnalyzerPath(state, project, fileName))
                {
                    continue;
                }

                string message = $"{fileName} is not loaded from a trusted path for {UntrustedSpellingNote.Neutralise(project.ProjectName)}"
                    + UntrustedSpellingNote.For(project.Analyzers, fileName);
                string path = project.ProjectPath ?? project.ProjectName;
                BypassScanner.AddFinding(groups, NoPolicyRuleId, message, state.RepositoryRoot, path, 1, 1, project);
            }
        }
    }

    // SY-TIERLIST (case 0002): a project that declares the small or medium test tier
    // must receive the tier's banned-symbol lists as AdditionalFiles, and every test
    // project or test-support project must receive the TestProjects list, each at the
    // trusted package location, with the exact content the lint was built against.
    // The package's Sy11aAddTestProjectsGlobalConfig target adds the TestProjects
    // list for every project that is a test project or declares a non-empty tier
    // (R-027), and TierMedium for small and medium plus TierSmall for small on top
    // (R-022); a missing, moved or altered list would silently lift part of the
    // bans, so each list is checked per project and one finding is raised per list,
    // naming the project, the tier and the list. A large tier gets no tier list.
    //
    // A recorded test project whose trimmed tier is not exactly small, medium or
    // large is reported too: the SYT analyzers read the tier from the SDK-generated
    // editorconfig built from the same MSBuild values, so a missing or invalid value
    // means SYT0001 has nothing to stand on and the tier's lists are undefined. The
    // same holds for a non-test project with a non-empty invalid tier (test support).
    // For the same reason the CompilerVisibleProperty entries that carry the inputs
    // to the analyzers must stay listed, and the names alone do not prove what Csc
    // received: the manifest also records the exact path of the SDK-generated
    // editorconfig (review-3 must-fix 1) and the GenerateMSBuildEditorConfigFile
    // switch, and the file must be listed among the config files, readable, and say
    // what MSBuild recorded (ScanGeneratedEditorConfig): the three tier inputs and
    // the ten shape facts alike, so a consumer cannot strip the entries that carry
    // Sy11aTestTier, IsTestProject and IsTestingPlatformApplication (which would
    // silence SYT0001 and SYT0002) or the ones that carry the Sy11aShape* facts
    // (which would silence SYT0003-SYT0006 and SYT0009) after the package props
    // are imported. And for a valid tier, the recorded compile items must contain
    // the Sy11a.TestTier.g.cs stamp the package's Sy11aStampTestTier target writes,
    // under one of the recorded intermediate directories with exactly the expected
    // line, so a consumer target cannot drop the stamp and let SYT0002 skip the
    // references (R-028).
    private static void ScanTierBanLists(CheckState state,
        IReadOnlyList<CompiledProject> projects,
        BypassFileCache cache,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        foreach (CompiledProject project in projects)
        {
            // The profile-mode signal runs for every compiled project, independent of
            // the tier applicability below: SYA0003 skips test projects, so the
            // production projects where a stray signal matters most are exactly the
            // ones the tier loop would never reach.
            ScanProfileModeSignal(state, project, groups);
            // The tier role runs for every compiled project too, for the same reason:
            // in profile mode no folder layout tells production from test support, so
            // a project that declares the tier must declare the role as well - and
            // the production projects are exactly the ones the tier loop below never
            // reaches.
            ScanTierRole(state, project, cache, groups);
            ScanTierBanListsForProject(state, project, groups);
        }
    }

    private static void ScanTierBanListsForProject(CheckState state, CompiledProject project,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string? tier = PackageLocation.GetProperty(project, PackageLocation.Properties.TestTier)?.Trim();
        string? evaluatedTier = PackageLocation.GetProperty(project, PackageLocation.Properties.EvalTestTier)?.Trim();
        bool isValidTier = IsValidTier(tier);
        bool isTestProject = IsTestOrSupportProject(project);
        if (!IsTierCheckApplicable(tier, evaluatedTier, isTestProject))
        {
            EmitMissingProductionListFinding(state, project, groups);
            return;
        }

        ScanEvaluatedTierInputs(state, project, groups);

        if (!isValidTier)
        {
            EmitInvalidTierFinding(state, project, tier, isTestProject, groups);
        }

        ScanCompilerVisibleProperties(state, project, groups);
        ScanGeneratedEditorConfig(state, project, groups);

        EmitMissingTierListFindings(state, project, tier, groups);

        EmitTestTierStampFindingIfMissing(state, project, tier, isValidTier, groups);
    }

    private static void EmitTestTierStampFindingIfMissing(CheckState state, CompiledProject project,
        string? tier, bool isValidTier, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (!isValidTier || ProjectHasTestTierStamp(project, tier!))
        {
            return;
        }

        EmitMissingTestTierStampFinding(state, project, tier!, groups);
    }

    private static bool IsValidTier(string? tier)
        => tier is "small" or "medium" or "large";

    private static bool IsTierCheckApplicable(string? tier, string? evaluatedTier, bool isTestProject)
        => isTestProject || !string.IsNullOrEmpty(tier) || !string.IsNullOrEmpty(evaluatedTier);

    private static void AddTierListFinding(CheckState state, CompiledProject project, string message,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string path = project.ProjectPath ?? project.ProjectName;
        BypassScanner.AddFinding(groups, TierListRuleId, message, state.RepositoryRoot, path, 1, 1, project);
    }

    private static void EmitInvalidTierFinding(CheckState state, CompiledProject project,
        string? tier, bool isTestProject, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        // In profile mode a project that declares a tier but is neither a test
        // project nor declared test support is the tier-role case (SY-TIERROLE):
        // this wording calls such a project test support, which the tier-role
        // finding contradicts, so the project is reported once, by that rule (a
        // project the package does not reach is SY-NOPOLICY's case and keeps
        // this invalid-tier finding).
        if (IsTierRoleCase(state, project))
        {
            return;
        }

        string role = isTestProject ? "a test project" : "test support";
        string message = $"{UntrustedSpellingNote.Neutralise(project.ProjectName)} is {role} without a valid Sy11aTestTier: '{UntrustedSpellingNote.Neutralise(tier ?? string.Empty)}' is not one of small, medium or large";
        AddTierListFinding(state, project, message, groups);
    }

    private static void EmitMissingTierListFindings(CheckState state, CompiledProject project, string? tier,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        foreach ((string name, string hash) in CollectRequiredTierLists(tier))
        {
            if (ProjectHasTrustedTierList(state, project, name, hash))
            {
                continue;
            }

            EmitMissingTierListFinding(state, project, tier, name, groups);
        }
    }

    private static IEnumerable<(string Name, string Hash)> CollectRequiredTierLists(string? tier)
    {
        yield return (PackageLocation.TestProjectsListName, AuditedSdk.TestProjectsListHash);
        (string Name, string Hash)[]? tierLists = GetRequiredTierLists(tier);
        if (tierLists is null)
        {
            yield break;
        }

        foreach ((string Name, string Hash) entry in tierLists)
        {
            yield return entry;
        }
    }

    private static void EmitMissingTierListFinding(CheckState state, CompiledProject project, string? tier,
        string name, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string untrustedSpellingNote = UntrustedSpellingNote.For(project.AdditionalFiles, name);
        string message = name is PackageLocation.TestProjectsListName
            ? $"the test-project rules require {name}; it is missing, moved or altered for {UntrustedSpellingNote.Neutralise(project.ProjectName)}{untrustedSpellingNote}"
            : $"the {tier} test tier requires {name}; it is missing, moved or altered for {UntrustedSpellingNote.Neutralise(project.ProjectName)}{untrustedSpellingNote}";
        AddTierListFinding(state, project, message, groups);
    }

    // A production project (no test flag, no tier: the package's
    // Sy11aAddProductionBannedSymbols condition) must receive the production list from
    // the trusted package location; a dropped or replaced entry would lift its bans.
    private static void EmitMissingProductionListFinding(CheckState state, CompiledProject project,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        // Profile mode (inject, #1221): sy11a.inject.targets imports the verified
        // Sy11a.Analyzers.targets copy, so the list is added from that copy, and
        // ProjectHasTrustedTierList passes the inject policy on, so the copy is the
        // trusted list there and a dropped or foreign list is a finding as elsewhere.
        // A project the package is not applied to gets SY-NOPOLICY (ScanNoPolicy); its
        // targets never ran, so the missing list is not a separate finding.
        if (!PackageLocation.IsPackageApplied(state.Trust, state.RepositoryRoot, state.SelfPolicy, project, state.Inject))
        {
            return;
        }

        const string name = PackageLocation.ProductionListName;
        if (ProjectHasTrustedTierList(state, project, name, AuditedSdk.ProductionListHash))
        {
            return;
        }

        string untrustedSpellingNote = UntrustedSpellingNote.For(project.AdditionalFiles, name);
        string message = $"the production-project rules require {name}; it is missing, moved or altered for {UntrustedSpellingNote.Neutralise(project.ProjectName)}{untrustedSpellingNote}";
        AddTierListFinding(state, project, message, groups);
    }

    private static void EmitMissingTestTierStampFinding(CheckState state, CompiledProject project, string tier,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string message = $"the {tier} test tier requires the stamp {StampFileName} among the compile items; it is missing, moved or altered for {UntrustedSpellingNote.Neutralise(project.ProjectName)}";
        AddTierListFinding(state, project, message, groups);
    }

    // A project is covered when either value says so (round-6 review of 0002 M1,
    // should-fix 2): the evaluation-time values are what dotnet test and the SDK's
    // test discovery read, the run-time values are what the recording target and
    // the SYT analyzers read. A target that reassigns the properties at execution
    // time escapes neither view.
    internal static bool IsTestOrSupportProject(CompiledProject project)
    {
        return IsFlagOn(PackageLocation.GetProperty(project, PackageLocation.Properties.IsTestProject))
            || IsFlagOn(PackageLocation.GetProperty(project, PackageLocation.Properties.IsTestingPlatformApplication))
            || IsFlagOn(PackageLocation.GetProperty(project, PackageLocation.Properties.EvalIsTestProject))
            || IsFlagOn(PackageLocation.GetProperty(project, PackageLocation.Properties.EvalIsTestingPlatformApplication));
    }

    // The tier a project declares: the run-time value (the one the SYT analyzers
    // read) when it is not empty, the evaluation-time value (the one `dotnet test`
    // and the SDK's test discovery read) otherwise. A target that clears the
    // run-time tier leaves the evaluated one, and the role the project declares
    // is the same either way.
    private static string DeclaredTier(CompiledProject project)
    {
        string tier = PackageLocation.GetProperty(project, PackageLocation.Properties.TestTier)?.Trim() ?? string.Empty;
        if (tier.Length > 0)
        {
            return tier;
        }

        return PackageLocation.GetProperty(project, PackageLocation.Properties.EvalTestTier)?.Trim() ?? string.Empty;
    }

    // A project declares a tier when the run-time or the evaluation-time value
    // is not empty (the two values DeclaredTier reads).
    private static bool DeclaresTestTier(CompiledProject project)
        => DeclaredTier(project).Length > 0;

    // A project declares test support when the run-time or the evaluation-time
    // flag is on: the flag says the project exists for the tests, which is the
    // role a production project may declare next to a tier. The flag picks the
    // lenient role, so it is matched untrimmed (#1246 ruling 3): a padded true
    // declares nothing.
    private static bool IsDeclaredTestSupport(CompiledProject project)
    {
        return IsFlagOn(PackageLocation.GetProperty(project, PackageLocation.Properties.TestSupport))
            || IsFlagOn(PackageLocation.GetProperty(project, PackageLocation.Properties.EvalTestSupport));
    }

    // SY-TIERROLE (profile mode, operator 2026-11-12, #1246 slice F): the tier
    // gives a project the test-project rules (CA2007, MA0004 and VSTHRD111 off,
    // the test banned lists). In profile mode no folder layout tells production
    // from test support - the layout root is null there on purpose (decision
    // 0008) - so the role must be declared: a production project that declares
    // the tier would silently run on the weaker rules. The finding names the
    // project and the tier it declares.
    private static void ScanTierRole(CheckState state, CompiledProject project, BypassFileCache cache,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (!IsTierRoleCase(state, project))
        {
            return;
        }

        string tier = DeclaredTier(project);
        string message = $"{UntrustedSpellingNote.Neutralise(project.ProjectName)} declares Sy11aTestTier '{UntrustedSpellingNote.Neutralise(tier)}' but is neither a test project (IsTestProject, IsTestingPlatformApplication) nor declared test support (Sy11aTestSupport)";
        AddTierRoleFinding(state, project, message, cache, groups);
    }

    // The case SY-TIERROLE reports: profile mode (the inject is active), a
    // declared tier, no test flag, no declared test support and the package
    // reaching the project. A project the package does not reach is SY-NOPOLICY's
    // case: it keeps the SY-TIERLIST invalid-tier finding.
    private static bool IsTierRoleCase(CheckState state, CompiledProject project)
    {
        return state.Inject is not null
            && DeclaresTestTier(project)
            && !IsTestOrSupportProject(project)
            && !IsDeclaredTestSupport(project)
            && PackageLocation.IsPackageApplied(state.Trust, state.RepositoryRoot, state.SelfPolicy, project, state.Inject);
    }

    // The finding is anchored at every <Sy11aTestTier> element of the
    // project's own chain and of the in-repository files it imported
    // (TierDeclarationCandidates): the line of the element and the column of its
    // opening tag, the way SY-BUILDPROP is anchored at the line that sets the
    // property (BuildFileScanner.ScanBuildFilesForProperty). Every element
    // counts, whatever its text and whatever its condition: the value decides
    // which tier is declared, not whether the element declares one, so a tier
    // written as a property reference, as an entity or inside a CDATA section
    // is reported too. In profile mode a finding fails only when its line is
    // among the changed lines, so a finding at the project file's first line
    // never fails on the change that added the tier.
    private static void AddTierRoleFinding(CheckState state, CompiledProject project, string message,
        BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        bool declared = false;
        foreach (string file in TierDeclarationCandidates(state, project, cache))
        {
            foreach ((int line, int column) in TierElementAnchors(file, cache))
            {
                BypassScanner.AddFinding(groups, TierRoleRuleId, message, state.RepositoryRoot, file,
                    line, column, project);
                declared = true;
            }
        }

        if (declared)
        {
            return;
        }

        // No element in the chain or the imported files: the tier comes from
        // outside the repository, from the environment or from a command-line
        // property.
        BypassScanner.AddFinding(groups, TierRoleRuleId, message, state.RepositoryRoot,
            project.ProjectPath ?? project.ProjectName, 1, 1, project);
    }

    // The <Sy11aTestTier> elements of one build file: the line of every
    // element's opening tag and the column of that tag, one anchor per line
    // (the first element on it). The value of an element does not decide
    // whether it declares a tier, so no text is read.
    private static IEnumerable<(int Line, int Column)> TierElementAnchors(string file, BypassFileCache cache)
    {
        BuildFileIndex index = cache.GetBuildFileIndex(file);
        if (!index.ElementOpens.TryGetValue(PackageLocation.Properties.TestTier,
            out IReadOnlyList<(int Line, int Column)>? opens))
        {
            yield break;
        }

        int previousLine = 0;
        foreach ((int line, int column) in opens)
        {
            if (line != previousLine)
            {
                previousLine = line;
                yield return (line, column);
            }
        }
    }

    // The files that can declare the tier for this project: the project file
    // first, then the build files in its own directory and in every ancestor
    // directory up to the repository root, nearest first, then (#1246 ruling
    // 1) every in-repository file the build recorded the project importing,
    // in import order (BypassFileCache.InRepositoryImports: not the project
    // file, not build output). The union keeps every anchor the chain gave
    // and adds the files imported from outside the chain, such as an
    // `eng/tier.props` imported from Directory.Build.props.
    private static IEnumerable<string> TierDeclarationCandidates(CheckState state, CompiledProject project,
        BypassFileCache cache)
    {
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        if (project.ProjectPath is not null)
        {
            _ = seen.Add(project.ProjectPath);
            yield return project.ProjectPath;
        }

        foreach (string directory in ProjectDirectoryChain(state, project))
        {
            foreach (string candidate in BuildFilesInDirectory(cache, directory))
            {
                if (seen.Add(candidate))
                {
                    yield return candidate;
                }
            }
        }

        foreach (string imported in cache.InRepositoryImports(project))
        {
            if (seen.Add(imported))
            {
                yield return imported;
            }
        }
    }

    // The build files in one directory: the ones whose directory is that
    // directory, except the project files: a project file is a project of its
    // own and imports nothing, so a tier element in another project's file
    // declares nothing for this one. The project's own project file is in the
    // chain on its own (TierDeclarationCandidates).
    //
    // The comparison is the house's path comparison
    // (TrustRoots.PathComparison): case-insensitive on Windows, ordinal
    // elsewhere, so `Src/` and `src/` are two directories on Linux and a
    // project never anchors in the other one's build files.
    private static IEnumerable<string> BuildFilesInDirectory(BypassFileCache cache, string directory)
    {
        foreach (string candidate in cache.GetBuildFiles())
        {
            if (IsProjectFile(candidate))
            {
                continue;
            }

            if (string.Equals(Path.GetDirectoryName(candidate), directory, TrustRoots.PathComparison))
            {
                yield return candidate;
            }
        }
    }

    // The file of a project of its own: the project files are the ones the
    // build file set holds next to the props and the targets files
    // (BypassFileCache.IsBuildFileName).
    private static bool IsProjectFile(string file)
        => file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    // The directories MSBuild imports build files from for a project: its own
    // directory and every ancestor directory up to the repository root.
    private static IEnumerable<string> ProjectDirectoryChain(CheckState state, CompiledProject project)
    {
        string? directory = project.ProjectPath is null ? null : Path.GetDirectoryName(project.ProjectPath);
        while (!string.IsNullOrEmpty(directory))
        {
            yield return directory;
            if (string.Equals(directory, state.RepositoryRoot, TrustRoots.PathComparison))
            {
                yield break;
            }

            string? parent = Path.GetDirectoryName(directory);
            if (string.Equals(parent, directory, StringComparison.Ordinal))
            {
                yield break;
            }

            directory = parent;
        }
    }

    // SY-TIERLIST (round-6 review of 0002 M1, should-fix 2): the tier inputs MSBuild
    // evaluates are not the ones the SYT analyzers read when a target reassigns
    // IsTestProject, IsTestingPlatformApplication or Sy11aTestTier at execution time
    // - `dotnet test` and the SDK's test discovery keep the evaluation-time values,
    // while the generated editorconfig and this manifest carry the run-time ones, so
    // a project could pass the tier scan under a `false` that nothing outside the
    // build ever sees. The targets therefore record the evaluation-time values next
    // to the run-time ones (sy11a-lint.targets) and this check reports every
    // difference: booleans compare case-insensitively and untrimmed (#1246 ruling
    // 3: a target that re-pads a flag is a real difference), the tier ordinally
    // and trimmed (the package reads `$(Sy11aTestTier.Trim())`, so a difference
    // made only of whitespace changes nothing). The
    // same difference can also arise legitimately when targets that load after the
    // capture point set one of the properties (the rest of Microsoft.NET.Sdk.targets
    // or a layered SDK's Sdk.targets - sy11a-lint.targets names them); those projects
    // are findings too, so the message points at the fix for that case: set the
    // property explicitly in the project file, which is evaluated before the capture.
    private static void ScanEvaluatedTierInputs(CheckState state, CompiledProject project,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        List<string> differences = [];
        // The three comparisons are one table so the repeated call shape cannot re-clone (SYA1201).
        (string Evaluated, string Recorded, string Name, bool IsTier)[] inputs =
        [
            (PackageLocation.Properties.EvalIsTestProject, PackageLocation.Properties.IsTestProject, "IsTestProject", false),
            (PackageLocation.Properties.EvalIsTestingPlatformApplication, PackageLocation.Properties.IsTestingPlatformApplication, "IsTestingPlatformApplication", false),
            (PackageLocation.Properties.EvalTestTier, PackageLocation.Properties.TestTier, "Sy11aTestTier", true),
        ];
        foreach ((string evaluated, string recorded, string name, bool isTier) in inputs)
        {
            CompareTierInput(PackageLocation.GetProperty(project, evaluated),
                PackageLocation.GetProperty(project, recorded),
                name, isTier, differences);
        }
        if (differences.Count is 0)
        {
            return;
        }

        string message = $"{UntrustedSpellingNote.Neutralise(project.ProjectName)}'s evaluation-time tier inputs differ from the values recorded at compile time: {string.Join("; ", differences)}; if this is a legitimate difference, set the property explicitly in the project file";
        AddTierListFinding(state, project, message, groups);
    }

    private static void CompareTierInput(string? evaluated, string? recorded, string name, bool isTier,
        List<string> differences)
    {
        string evaluatedValue = evaluated ?? string.Empty;
        string recordedValue = recorded ?? string.Empty;
        if (isTier)
        {
            evaluatedValue = evaluatedValue.Trim();
            recordedValue = recordedValue.Trim();
        }

        StringComparison comparison = isTier ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(evaluatedValue, recordedValue, comparison))
        {
            return;
        }

        differences.Add($"{name} evaluated '{UntrustedSpellingNote.Neutralise(evaluatedValue)}' but the build recorded '{UntrustedSpellingNote.Neutralise(recordedValue)}'");
    }

    private static bool IsFlagOn(string? value)
        => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    // The CompilerVisibleProperty entries the SYT analyzers read the tier inputs and
    // the test-project shape facts from must be listed: a consumer can Remove them
    // after the package props are imported, and the analyzers would then read nothing
    // no matter what MSBuild recorded (SYT0001-SYT0002 for the tier, SYT0003-SYT0006
    // and SYT0009 for the shape facts). One finding names every missing entry.
    private static void ScanCompilerVisibleProperties(CheckState state, CompiledProject project,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string[] missingVisibleProperties =
        [
            .. _tierVisibleProperties
                .Where(name => !project.CompilerVisibleProperties.Contains(name, StringComparer.OrdinalIgnoreCase)),
        ];
        if (missingVisibleProperties.Length is 0)
        {
            return;
        }

        string message = $"the analyzers' tier inputs require the CompilerVisibleProperty entries {string.Join(", ", missingVisibleProperties)}; they are missing for {UntrustedSpellingNote.Neutralise(project.ProjectName)}";
        AddTierListFinding(state, project, message, groups);
    }

    // The project's own SDK-generated editorconfig (review-3 must-fix 1). The old
    // exemption trusted any <intdir>/<Project>.GeneratedMSBuildEditorConfig.editorconfig
    // by name and folder and never opened it, so a consumer could turn the generator
    // off, rewrite the file after the SDK wrote it, or feed a look-alike at obj/ and
    // the analyzers would read forged tier inputs. The manifest now records the exact
    // path (sy11a-lint.targets, from $(GeneratedMSBuildEditorConfigFile) or the SDK's
    // default computed the same way) plus the GenerateMSBuildEditorConfigFile switch,
    // so for every project the tier scan covers this check requires the switch to be
    // empty or true (round-5 review of 0002 M1, finding 2), the recorded path to be
    // among the config files Csc received, the file to be readable, to say
    // `is_global = true` and to carry only the lines GenerateMSBuildEditorConfig-
    // FileCore writes - blank lines, comments, the `is_global` line, one
    // `build_property.<name>` line per CompilerVisibleProperty value and, when the
    // build declares CompilerVisibleItemMetadata items, one `[<full path>]` section
    // per item carrying only `build_metadata.<ItemType>.<MetadataName>` lines
    // (round-6 review, should-fix 1). A relative or glob section header, any other
    // key inside a section, a foreign key or an unparseable line is a finding of its
    // own (round-5 review, finding 1) - and the global-section values must equal the
    // recorded ones.
    // Fail closed like the stamp check: a path that was not recorded, a file that
    // cannot be read, a file the compiler would not read as global, a foreign line
    // and every mismatched key are findings of their own; a key missing from the file
    // counts as a mismatch, the booleans compare case-insensitively, the tier and
    // the shape facts compare ordinally (the shape values are computed strings, not
    // booleans), and the last assignment in the file wins.
    private static void ScanGeneratedEditorConfig(CheckState state, CompiledProject project,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string recorded = PackageLocation.GetProperty(project, PackageLocation.Properties.GeneratedEditorConfigFile)
            ?.Trim() ?? string.Empty;
        string path = project.ProjectPath ?? project.ProjectName;

        ScanGenerateEditorConfigSwitch(state, project, path, groups);

        if (recorded.Length is 0)
        {
            string message = $"the analyzers' tier inputs require the SDK-generated editorconfig; {UntrustedSpellingNote.Neutralise(project.ProjectName)} records no GeneratedMSBuildEditorConfigFile path";
            BypassScanner.AddFinding(groups, TierListRuleId, message, state.RepositoryRoot, path, 1, 1, project);
            return;
        }

        if (!project.ConfigFiles.Any(file => PathHelper.PathsEqual(file, recorded)))
        {
            string message = $"the generated editorconfig {UntrustedSpellingNote.Neutralise(recorded)} is not among the config files the build fed to the compiler for {UntrustedSpellingNote.Neutralise(project.ProjectName)}";
            BypassScanner.AddFinding(groups, TierListRuleId, message, state.RepositoryRoot, path, 1, 1, project);
            return;
        }

        string[]? lines = TryReadGeneratedEditorConfig(state, project, path, recorded, groups);
        if (lines is null)
        {
            return;
        }

        (Dictionary<string, string> fileValues, bool compare) = ScanGeneratedValues(state, project, path, recorded, lines, groups);
        if (!compare)
        {
            return;
        }

        ScanGeneratedValueMismatches(state, project, path, recorded, fileValues, groups);
    }

    // The second layer of the generator check (SY-BUILDPROP is the first, at the
    // build-file line): with any value but the SDK default (empty) or an explicit
    // true the SDK writes no editorconfig and the SYT analyzers read no tier input
    // at all. The manifest records the value, so this also catches switches set
    // outside the repository's build files. The value is compared untrimmed
    // (#1246 ruling 3): the SDK compares `== 'true'` and `== ''` exactly, so a
    // padded true writes no editorconfig.
    private static void ScanGenerateEditorConfigSwitch(CheckState state, CompiledProject project, string path,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string generator = PackageLocation.GetProperty(project, PackageLocation.Properties.GenerateMSBuildEditorConfigFile)
            ?? string.Empty;
        if (generator.Length is 0 || string.Equals(generator, "true", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string message = $"the analyzers' tier inputs require the SDK-generated editorconfig; {UntrustedSpellingNote.Neutralise(project.ProjectName)} records GenerateMSBuildEditorConfigFile '{UntrustedSpellingNote.Neutralise(generator)}'";
        BypassScanner.AddFinding(groups, TierListRuleId, message, state.RepositoryRoot, path, 1, 1, project);
    }

    // Per #572: the lines come from the bytes the scan-time trust check hashed when
    // the run carries a snapshot; only a caller that passed none reads the disk. The
    // snapshot is keyed by the `project.ConfigFiles` entry `recorded` names, and an
    // entry the snapshot does not hold is a file the trust check could not read - the
    // same as an unreadable file, so nothing unhashed is ever parsed.
    private static string[]? TryReadGeneratedEditorConfig(CheckState state, CompiledProject project, string path,
        string recorded, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string[]? lines = EditorConfigLines(state, project, recorded);
        if (lines is not null)
        {
            return lines;
        }

        string message = $"the generated editorconfig {UntrustedSpellingNote.Neutralise(recorded)} is missing or unreadable for {UntrustedSpellingNote.Neutralise(project.ProjectName)}";
        BypassScanner.AddFinding(groups, TierListRuleId, message, state.RepositoryRoot, path, 1, 1, project);
        return null;
    }

    private static string[]? EditorConfigLines(CheckState state, CompiledProject project, string recorded)
    {
        if (state.ConfigFiles is not { } snapshot)
        {
            return TryReadAllLines(recorded);
        }

        string? entry = ConfigFileEntry(project, recorded);
        return entry is not null && snapshot.TryGetLines(entry, out string[]? lines) ? lines : null;
    }

    // Same #572 rule as EditorConfigLines, for the whole text the generated-code
    // editorconfig comparison needs.
    private static string? GeneratedCodeConfigText(CheckState state, CompiledProject project, string recorded)
    {
        if (state.ConfigFiles is not { } snapshot)
        {
            return TryReadAllText(recorded);
        }

        string? entry = ConfigFileEntry(project, recorded);
        return entry is not null && snapshot.TryGetText(entry, out string? text) ? text : null;
    }

    // The entry of `project.ConfigFiles` that `recorded` names, or null when the
    // manifest lists no such file (every caller reports that case itself).
    private static string? ConfigFileEntry(CompiledProject project, string recorded)
    {
        foreach (string file in project.ConfigFiles)
        {
            if (PathHelper.PathsEqual(file, recorded))
            {
                return file;
            }
        }

        return null;
    }

    private static string[]? TryReadAllLines(string path)
    {
        try
        {
            return File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? TryReadAllText(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void ScanGeneratedValueMismatches(CheckState state, CompiledProject project, string path,
        string recorded, Dictionary<string, string> fileValues,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        List<string> mismatched = [];
        foreach ((string propertyName, string editorConfigKey, bool compareOrdinal) in _tierEditorConfigKeys)
        {
            string recordedValue = project.Properties.TryGetValue(propertyName, out string? value) ? value.Trim() : string.Empty;
            if (!fileValues.TryGetValue(editorConfigKey, out string? fileValue))
            {
                mismatched.Add(editorConfigKey);
                continue;
            }

            StringComparison comparison = compareOrdinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (!string.Equals(fileValue, recordedValue, comparison))
            {
                mismatched.Add(editorConfigKey);
            }
        }

        if (mismatched.Count is 0)
        {
            return;
        }

        string message = $"the generated editorconfig {UntrustedSpellingNote.Neutralise(recorded)} disagrees with the recorded tier inputs for {UntrustedSpellingNote.Neutralise(project.ProjectName)}: {string.Join(", ", mismatched)}";
        BypassScanner.AddFinding(groups, TierListRuleId, message, state.RepositoryRoot, path, 1, 1, project);
    }

    // The generated editorconfig path the compiler actually received, or null when
    // the manifest records none or the compiler was not given it: the signal cannot
    // have reached the analyzers, and the tier path reports the missing or unlisted
    // file on its own for the projects it covers.
    private static string? TryGetReceivedEditorConfigPath(CompiledProject project)
    {
        string recorded = PackageLocation.GetProperty(project, PackageLocation.Properties.GeneratedEditorConfigFile)
            ?.Trim() ?? string.Empty;
        if (recorded.Length is 0
            || !project.ConfigFiles.Any(file => PathHelper.PathsEqual(file, recorded)))
        {
            return null;
        }

        return recorded;
    }

    private static (bool IsGlobal, bool IsSignal) ReadProfileModeSignalState(string[] lines)
    {
        Dictionary<string, string> fileValues = [with(StringComparer.OrdinalIgnoreCase)];
        (bool isGlobal, _) = ConfigFileScanner.CollectGlobalValues(
            lines, [ProfileModeEditorConfigKey], fileValues);
        return (isGlobal, fileValues.TryGetValue(ProfileModeEditorConfigKey, out string? profileMode)
            && string.Equals(profileMode, "true", StringComparison.OrdinalIgnoreCase));
    }

    // For EVERY compiled project - SYA0003 skips test projects and the tier scan only
    // covers tier-applicable ones, so the production projects a stray signal hits most
    // would never be reached - this checks that, when the inject is not active, the
    // generated editorconfig the compiler received carries no
    // `build_property.Sy11aProfileMode = true` line (a package's build/buildTransitive
    // props turned the signal on behind the run's back). Silent when the inject is
    // active, there is no generated editorconfig the compiler received, or the value
    // is not `true`; a file that is not global is a finding like the tier scan's
    // (Roslyn treats any section-less `is_global` key as global whatever its value,
    // and the SDK writes only `is_global = true`, so a non-global generated
    // editorconfig is itself the anomaly). Same rule id and message shape as the
    // tier scan.
    private static void ScanProfileModeSignal(CheckState state, CompiledProject project,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (state.Inject is not null)
        {
            return;
        }

        string? recorded = TryGetReceivedEditorConfigPath(project);
        if (recorded is null)
        {
            return;
        }

        string path = project.ProjectPath ?? project.ProjectName;
        string[]? lines = TryReadGeneratedEditorConfig(state, project, path, recorded, groups);
        if (lines is null)
        {
            return;
        }

        (bool isGlobal, bool isSignal) = ReadProfileModeSignalState(lines);
        if (!isGlobal)
        {
            BypassScanner.AddFinding(groups, TierListRuleId, NotGlobalMessage(recorded, project), state.RepositoryRoot, path, 1, 1, project);
            return;
        }

        if (!isSignal)
        {
            return;
        }

        string message = $"the generated editorconfig {UntrustedSpellingNote.Neutralise(recorded)} disagrees with the recorded tier inputs for {UntrustedSpellingNote.Neutralise(project.ProjectName)}: {ProfileModeEditorConfigKey}";
        BypassScanner.AddFinding(groups, TierListRuleId, message, state.RepositoryRoot, path, 1, 1, project);
    }

    // R-038 (#121, case 0001 M6 T62): the package's per-file generated-code
    // editorconfig must reach the compiler, like the tier lists must (SY-TIERLIST).
    // Without this check a consumer can drop the EditorConfigFiles item, delete the
    // file or alter its content and get the <auto-generated> bypass back. For every
    // project the package is applied to, the manifest must record the exact path (the
    // package's evaluation-time $(Sy11aGeneratedCodeConfigFile), recorded by
    // sy11a-lint.targets), the file must be among the config files Csc received, the
    // file must be readable, and its content must be what the lint recomputes from
    // the recorded compile items with the same filter, EF name patterns, section
    // escaping and line endings as the package's Sy11aComputeGeneratedCodeLines task
    // (GeneratedCodeConfigContentMatches). The obj/bin filter has a blind spot the
    // content comparison cannot see: a consumer can point $(BaseIntermediateOutputPath)
    // or $(BaseOutputPath) at a source folder, the task and the recompute both skip
    // those items, and the content matches - so a compile item under a recorded obj or
    // bin root that git tracks is its own finding (TrackedCompileUnderRecordedOutput-
    // Root); real build output is never tracked. One finding per project, at the
    // project file, line 1, like SY-TIERLIST.
    private static void ScanGeneratedCodeConfig(CheckState state, CompiledProject project,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (!PackageLocation.IsPackageApplied(state.Trust, state.RepositoryRoot, state.SelfPolicy, project, state.Inject,
            state.ConfigFiles))
        {
            return;
        }

        string? failure = GeneratedCodeConfigFailure(state, project);
        if (failure is null)
        {
            return;
        }

        string path = project.ProjectPath ?? project.ProjectName;
        BypassScanner.AddFinding(groups, GeneratedCodeRuleId, failure, state.RepositoryRoot, path, 1, 1, project);
    }

    private static string? GeneratedCodeConfigFailure(CheckState state, CompiledProject project)
    {
        string recorded = PackageLocation.GetGeneratedCodeConfigFile(project)?.Trim() ?? string.Empty;
        if (recorded.Length is 0)
        {
            return $"{UntrustedSpellingNote.Neutralise(project.ProjectName)} records no Sy11aGeneratedCodeConfigFile path; the package's generated-code editorconfig was not fed to the compiler";
        }

        if (!project.ConfigFiles.Any(file => PathHelper.PathsEqual(file, recorded)))
        {
            return $"the package's generated-code editorconfig {UntrustedSpellingNote.Neutralise(recorded)} is not among the config files the build fed to the compiler for {UntrustedSpellingNote.Neutralise(project.ProjectName)}";
        }

        string? actual = GeneratedCodeConfigText(state, project, recorded);
        if (actual is null)
        {
            return $"the package's generated-code editorconfig {UntrustedSpellingNote.Neutralise(recorded)} is missing or unreadable for {UntrustedSpellingNote.Neutralise(project.ProjectName)}";
        }

        if (!GeneratedCodeConfigContentMatches(state, project, actual))
        {
            return $"the package's generated-code editorconfig {UntrustedSpellingNote.Neutralise(recorded)} is missing, altered or stale for {UntrustedSpellingNote.Neutralise(project.ProjectName)}";
        }

        return TrackedCompileUnderRecordedOutputRoot(state, project);
    }

    // Recomputes the exact content the package's Sy11aComputeGeneratedCodeLines task
    // (precompiled in the package, inline in this repository's own build) writes
    // and compares it with the file's actual content: `is_global = true`, then one `[<escaped full path>]` plus `generated_code` pair per compile item in
    // item order, '\n' line endings (the task builds one StringBuilder and writes it
    // directly, never through a TaskItem). The obj/bin filter is the task's: an item
    // under the recorded full path of $(BaseIntermediateOutputPath) or
    // $(BaseOutputPath) gets no section, and one appearing anyway is a mismatch. The
    // task's package filter reads the NuGetPackageId metadata, which a manifest
    // compile item does not carry, so an item under the recorded NuGetPackageRoot
    // stands in for package content here - a stand-in that cannot be exact, because
    // an item a package adds from its build targets without that metadata passes the
    // task's filter and gets a `generated_code = false` section. An untracked item
    // there may therefore be either absent or present as exactly a `false` section
    // (a name matching an EF migration inside a package is not R-038's exception);
    // a tracked item under the package root is repository source, not the filtered
    // package content the stand-in models, and must have its exact section like any
    // other item. A `true` for a package item, an extra section, a dropped section
    // and every other difference are a mismatch. Every other item must appear with
    // the task's value, in item order.
    // Internal for InternalsVisibleTo; it is pure so the small test suite can cover each branch.
    internal static bool GeneratedCodeConfigContentMatches(CheckState state, CompiledProject project, string actual)
    {
        const string header = "is_global = true\n";
        if (!actual.StartsWith(header, StringComparison.Ordinal))
        {
            return false;
        }

        string? objDirectory = RecordedDirectory(PackageLocation.GetBaseIntermediateOutputPath(project));
        string? outDirectory = RecordedDirectory(PackageLocation.GetBaseOutputPath(project));
        string? packageRoot = RecordedDirectory(
            PackageLocation.GetProperty(project, PackageLocation.Properties.NuGetPackageRoot));

        int position = header.Length;
        foreach (string compileFile in project.CompileFiles)
        {
            string fullPath = InlineTaskFullPath(compileFile);
            if ((objDirectory is not null && InlineTaskIsUnder(fullPath, objDirectory))
                || (outDirectory is not null && InlineTaskIsUnder(fullPath, outDirectory)))
            {
                continue;
            }

            bool packageItem = packageRoot is not null && InlineTaskIsUnder(fullPath, packageRoot);
            string section = '[' + EscapeSectionName(fullPath) + "]\n";
            if (!actual.AsSpan(position).StartsWith(section, StringComparison.Ordinal))
            {
                if (!packageItem)
                {
                    return false;
                }

                if (state.Tracked.IsTracked(fullPath))
                {
                    // A tracked file under the packages root is repository source,
                    // not the NuGetPackageId-filtered package content the stand-in
                    // models: its section must be there like every other item's.
                    return false;
                }

                // The task filtered this package file by NuGetPackageId metadata,
                // which the package-root stand-in cannot see: an untracked item's
                // section may be absent here.
                continue;
            }

            string value = EfMigrationFileName.IsMatch(Path.GetFileName(fullPath)) && !packageItem
                ? "generated_code = true\n"
                : "generated_code = false\n";
            if (!actual.AsSpan(position + section.Length).StartsWith(value, StringComparison.Ordinal))
            {
                return false;
            }

            position += section.Length + value.Length;
        }

        return position == actual.Length;
    }

    // The obj/bin filter's blind spot (R-038): a consumer can point
    // $(BaseIntermediateOutputPath) or $(BaseOutputPath) at a source folder (or the
    // project directory); the package's inline task and the recompute above then skip
    // those compile items the same way, the content matches, and the files fall back
    // to the <auto-generated> header heuristic. Real build output is never tracked by
    // git, so an item under a recorded obj or bin root that state.Tracked reports as
    // tracked (the same check CompiledProject.IsBuildOutput's exemption uses) is
    // hidden source: SY-GENERATED naming the file and the root. IsTracked fails
    // closed - with git unavailable nothing counts as tracked and the item keeps
    // being skipped as build output - and untracked items under the roots always
    // keep being skipped: that is what the roots are for.
    private static string? TrackedCompileUnderRecordedOutputRoot(CheckState state, CompiledProject project)
    {
        string? objDirectory = RecordedDirectory(PackageLocation.GetBaseIntermediateOutputPath(project));
        string? outDirectory = RecordedDirectory(PackageLocation.GetBaseOutputPath(project));
        if (objDirectory is null && outDirectory is null)
        {
            return null;
        }

        foreach (string compileFile in project.CompileFiles)
        {
            string fullPath = InlineTaskFullPath(compileFile);
            string? root;
            if (objDirectory is not null && InlineTaskIsUnder(fullPath, objDirectory))
            {
                root = objDirectory;
            }
            else if (outDirectory is not null && InlineTaskIsUnder(fullPath, outDirectory))
            {
                root = outDirectory;
            }
            else
            {
                root = null;
            }

            if (root is null || !state.Tracked.IsTracked(fullPath))
            {
                continue;
            }

            return $"{UntrustedSpellingNote.Neutralise(fullPath)} is tracked source under the build's output root {UntrustedSpellingNote.Neutralise(root)}; it would escape analysis (R-038)";
        }

        return null;
    }

    // One recorded root as the inline task sees it: a full path with a trailing
    // separator, or null when nothing was recorded (the task skips the obj/bin filter
    // when $(BaseIntermediateOutputPath) / $(BaseOutputPath) is empty; an empty
    // NuGetPackageRoot filters nothing).
    private static string? RecordedDirectory(string? recorded)
    {
        string value = (recorded ?? string.Empty).Trim();
        return value.Length is 0 ? null : AppendSeparator(InlineTaskFullPath(value));
    }

    // The full path exactly the way the inline task spells it: Path.GetFullPath, which
    // keeps the platform's own separators ('\') on Windows, where the section names
    // and the obj/bin filters are written the same way - not the forward-slash
    // canonical form PathHelper.NormalizeAbsolute produces, which would make every
    // Windows section name differ from the task's. An unspellable path falls back to
    // the recorded spelling.
    private static string InlineTaskFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException
            or NotSupportedException or System.Security.SecurityException)
        {
            return path;
        }
    }

    // The inline task's IsUnder: the comparison follows the platform's file system -
    // ordinal where file names are case-sensitive (Linux), case-insensitive where
    // they are not (Windows, macOS). PathHelper's comparison treats macOS as
    // case-sensitive, so this check mirrors the task instead of sharing that helper.
    private static bool InlineTaskIsUnder(string fullPath, string directory)
    {
        StringComparison comparison = Path.DirectorySeparatorChar == '\\'
            || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return fullPath.StartsWith(directory, comparison);
    }

    private static string AppendSeparator(string path)
    {
        // '/' and '\' are the task's two separators (on Unix both MSBuild separators
        // are '/'); a recorded root never ends in the other one, so the literals are
        // the task's check.
        if (path.Length is 0 || path[^1] is '/' or '\\')
        {
            return path;
        }

        return path + Path.DirectorySeparatorChar;
    }

    // The inline task's EscapeSectionName: section names are globs in Roslyn, so a
    // path must reach the section matcher as a literal - every glob metacharacter is
    // escaped with a backslash. A Windows path separator is rewritten to '/' first,
    // so nothing is left to escape there; a literal '\' remains possible on Unix and
    // is doubled like any other metacharacter.
    private static string EscapeSectionName(string path)
    {
        if (Path.DirectorySeparatorChar == '\\')
        {
            path = path.Replace('\\', '/');
        }

        return path
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("*", "\\*", StringComparison.Ordinal)
            .Replace("?", "\\?", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal)
            .Replace("]", "\\]", StringComparison.Ordinal)
            .Replace("{", "\\{", StringComparison.Ordinal)
            .Replace("}", "\\}", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal)
            .Replace("#", "\\#", StringComparison.Ordinal);
    }

    // Reads the file the way the compiler does and reports the structural findings
    // (round-5 review of 0002 M1, finding 1): the lint only honors the section-less
    // part of the file as global when it says `is_global = true` - Roslyn itself is
    // looser (the `is_global` key present at all, whatever its value, or the file
    // named exactly `.globalconfig`, makes it global), so the lint fails closed on
    // files the compiler would still read - and the SDK writes nothing but the
    // allowed shapes, so a file that fails either would make the lint read tier
    // inputs the compiler never sees, and the caller skips the
    // value comparison for it. Returns the effective global values and whether the
    // file is structurally the one GenerateMSBuildEditorConfigFileCore writes.
    private static (Dictionary<string, string> Values, bool Compare) ScanGeneratedValues(
        CheckState state, CompiledProject project, string path, string recorded, string[] lines,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        Dictionary<string, string> fileValues = [with(StringComparer.OrdinalIgnoreCase)];
        (bool isGlobal, List<int> foreignLines) = ConfigFileScanner.CollectGlobalValues(
            lines, [.. _tierEditorConfigKeys.Select(key => key.EditorConfigKey)], fileValues);

        if (!isGlobal)
        {
            BypassScanner.AddFinding(groups, TierListRuleId, NotGlobalMessage(recorded, project), state.RepositoryRoot, path, 1, 1, project);
        }

        foreach (int lineNumber in foreignLines)
        {
            string message = $"the generated editorconfig {UntrustedSpellingNote.Neutralise(recorded)} carries a line the SDK does not write for {UntrustedSpellingNote.Neutralise(project.ProjectName)} at {lineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)}: {UntrustedSpellingNote.Neutralise(lines[lineNumber - 1].Trim())}";
            BypassScanner.AddFinding(groups, TierListRuleId, message, state.RepositoryRoot, path, 1, 1, project);
        }

        return (fileValues, isGlobal && foreignLines.Count is 0);
    }

    // One message for the not-global generated editorconfig, shared by the tier scan
    // and the profile-mode signal so identical findings merge into one.
    private static string NotGlobalMessage(string recorded, CompiledProject project)
        => $"the generated editorconfig {UntrustedSpellingNote.Neutralise(recorded)} is not marked is_global = true for {UntrustedSpellingNote.Neutralise(project.ProjectName)}";

    private static readonly string[] _tierVisibleProperties =
    [
        "Sy11aTestTier",
        "IsTestProject",
        "IsTestingPlatformApplication",
        "Sy11aShapeComputed",
        "Sy11aShapeHasXunit3",
        "Sy11aShapeXunit3Inline",
        "Sy11aShapeXunit3Version",
        "Sy11aShapeTargetFrameworks",
        "Sy11aShapeReferenceTargetFrameworks",
        "Sy11aShapeMtpProperties",
        "Sy11aShapeHasCoverletMtp",
        "Sy11aShapeCoverletMtpInline",
        "Sy11aShapeCoverletMtpVersion",
    ];

    // The generated editorconfig keys paired with the recorded property each must
    // equal: GenerateMSBuildEditorConfigFileCore writes one `build_property.<name>`
    // line per CompilerVisibleProperty item, so these are the lines the SYT
    // analyzers actually read (case 0002) - the three tier inputs and the ten
    // test-project shape facts. The shape values are computed strings (versions,
    // ','-joined lists), not booleans, so they compare exactly (ordinal); the tier
    // compares ordinal too, only the booleans ignore case.
    private static readonly (string PropertyName, string EditorConfigKey, bool CompareOrdinal)[] _tierEditorConfigKeys =
    [
        ("Sy11aTestTier", "build_property.Sy11aTestTier", CompareOrdinal: true),
        ("IsTestProject", "build_property.IsTestProject", CompareOrdinal: false),
        ("IsTestingPlatformApplication", "build_property.IsTestingPlatformApplication", CompareOrdinal: false),
        ("Sy11aShapeComputed", "build_property.Sy11aShapeComputed", CompareOrdinal: true),
        ("Sy11aShapeHasXunit3", "build_property.Sy11aShapeHasXunit3", CompareOrdinal: true),
        ("Sy11aShapeXunit3Inline", "build_property.Sy11aShapeXunit3Inline", CompareOrdinal: true),
        ("Sy11aShapeXunit3Version", "build_property.Sy11aShapeXunit3Version", CompareOrdinal: true),
        ("Sy11aShapeTargetFrameworks", "build_property.Sy11aShapeTargetFrameworks", CompareOrdinal: true),
        ("Sy11aShapeReferenceTargetFrameworks", "build_property.Sy11aShapeReferenceTargetFrameworks", CompareOrdinal: true),
        ("Sy11aShapeMtpProperties", "build_property.Sy11aShapeMtpProperties", CompareOrdinal: true),
        ("Sy11aShapeHasCoverletMtp", "build_property.Sy11aShapeHasCoverletMtp", CompareOrdinal: true),
        ("Sy11aShapeCoverletMtpInline", "build_property.Sy11aShapeCoverletMtpInline", CompareOrdinal: true),
        ("Sy11aShapeCoverletMtpVersion", "build_property.Sy11aShapeCoverletMtpVersion", CompareOrdinal: true),
    ];

    // The profile-mode signal line. The inject adds the CompilerVisibleProperty and
    // sets the property true, so in profile mode the generated editorconfig
    // legitimately carries `build_property.Sy11aProfileMode = true`; outside
    // profile mode (`state.Inject` is null) only a referenced package's
    // build/buildTransitive props could put it there, and a `true` line is
    // reported like a mismatched key, for every compiled project
    // (ScanProfileModeSignal, review bypass, 0006).
    private const string ProfileModeEditorConfigKey = "build_property.Sy11aProfileMode";

    private const string StampFileName = "Sy11a.TestTier.g.cs";

    // The exact source line the package's Sy11aStampTestTier target writes for `tier`.
    internal static string TestTierStampLine(string tier)
        => $"[assembly: System.Reflection.AssemblyMetadata(\"Sy11aTestTier\", \"{tier}\")]";

    // True when the recorded compile items contain the tier stamp the package writes
    // (R-028): the exact file name, under one of the recorded intermediate directories,
    // and exactly the expected line as its only content. An unreadable file is a
    // mismatch: the check must fail closed.
    private static bool ProjectHasTestTierStamp(CompiledProject project, string tier)
    {
        string expectedLine = TestTierStampLine(tier);
        foreach (string compileFile in project.CompileFiles)
        {
            if (!string.Equals(Path.GetFileName(compileFile), StampFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!project.IntermediateDirectories.Any(directory => PathHelper.IsUnder(compileFile, directory)))
            {
                continue;
            }

            string[] lines;
            try
            {
                lines = File.ReadAllLines(compileFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (lines.Length is 1 && string.Equals(lines[0], expectedLine, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The banned-symbol lists each tier must get, with the SHA-256 the lint embedded
    // at build time (R-022): TierMedium rides the small and medium tiers, TierSmall
    // only small. The tier is compared exactly (ordinal): the SYT analyzer treats
    // anything but the exact lowercase tier names as invalid (SYT0001), so a casing
    // variant gets neither list, and ScanTierBanLists reports it.
    private static readonly (string Name, string Hash)[] _mediumTierLists =
    [
        (PackageLocation.TierMediumListName, AuditedSdk.TierMediumListHash),
    ];

    private static readonly (string Name, string Hash)[] _smallTierLists =
    [
        (PackageLocation.TierMediumListName, AuditedSdk.TierMediumListHash),
        (PackageLocation.TierSmallListName, AuditedSdk.TierSmallListHash),
    ];

    private static (string Name, string Hash)[]? GetRequiredTierLists(string? tier)
    {
        return tier switch
        {
            "medium" => _mediumTierLists,
            "small" => _smallTierLists,
            _ => null,
        };
    }

    private static bool ProjectHasTrustedTierList(CheckState state, CompiledProject project,
        string name, string expectedHash)
    {
        foreach (string additionalFile in project.AdditionalFiles)
        {
            if (!string.Equals(Path.GetFileName(additionalFile), name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (PackageLocation.IsTrustedTierListPath(state.Trust, state.RepositoryRoot, state.SelfPolicy,
                    project, additionalFile, expectedHash, state.RequireCompileTimeHashes, state.Inject))
            {
                return true;
            }
        }

        return false;
    }

    // The exact set of policy analyzer DLLs the run must load from a trusted path. Per
    // M4 review 3 finding 7 (verified filenames under the cached packages and the SDK);
    // Sy11a.Analyzers.Policy.dll since case 0001 M6 (the security review finding: a
    // project that drops it loses SYG0001 and its EF-migration exception is unchecked);
    // Sy11a.Analyzers.Architecture.dll, Sy11a.Metrics.dll and YamlDotNet.dll since case
    // 0003 T11 (the SYA0001..SYA0901 architecture analyzer, its shared metric library
    // and the manifest parser that ship next to the package's own dlls).
    private static readonly string[] _requiredPolicyDlls =
    [
        "Meziantou.Analyzer.dll",
        "Roslynator.CSharp.Analyzers.dll",
        "Microsoft.VisualStudio.Threading.Analyzers.CSharp.dll",
        "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll",
        "Microsoft.CodeAnalysis.CSharp.NetAnalyzers.dll",
        "Sy11a.Analyzers.Suppressors.dll",
        "Sy11a.Analyzers.TestGate.dll",
        "Sy11a.Analyzers.Policy.dll",
        "Sy11a.Analyzers.Architecture.dll",
        "Sy11a.Metrics.dll",
        "YamlDotNet.dll",
    ];

    // Per M4 fix 14 item 2: the previous exemption was a consumer-controlled bypass: any
    // project whose assembly name matched a required DLL's stem skipped that DLL's
    // trusted-path check, so a project named "Meziantou.Analyzer" would skip
    // Meziantou.Analyzer.dll. Narrow the exemption to (a) --self-policy (the operator has
    // declared they own the repository), (b) the package's own analyzer DLLs only, and
    // (c) the exact projects that produce them. The full path is compared with the OS
    // default casing rule so a consumer cannot match by casing on Windows.
    //
    // Per M4 fix 15: the exempt set is a fixed constant. Third-party analyzer DLLs
    // (Meziantou, Roslynator, VS Threading, BannedApi, NetAnalyzers) are never exempt;
    // the exemption exists for the package's own source projects only (the suppressors
    // project, the test-gate project since case 0002, and the SYG0001 policy project
    // since case 0001, R-038).
    private const string SuppressorsDllName = "Sy11a.Analyzers.Suppressors.dll";
    private const string TestGateDllName = "Sy11a.Analyzers.TestGate.dll";
    private const string PolicyDllName = "Sy11a.Analyzers.Policy.dll";
    private const string ArchitectureDllName = "Sy11a.Analyzers.Architecture.dll";
    private const string MetricsDllName = "Sy11a.Metrics.dll";
    private const string YamlDotNetDllName = "YamlDotNet.dll";

    private static bool IsOwnAnalyzerDll(string fileName)
    {
        return string.Equals(fileName, SuppressorsDllName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, TestGateDllName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, PolicyDllName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, ArchitectureDllName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, MetricsDllName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, YamlDotNetDllName, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] _exemptInTreeProjectPaths =
    [
        "src/Sy11a.Analyzers.Suppressors/Sy11a.Analyzers.Suppressors.csproj",
        "src/Sy11a.Analyzers.TestGate/Sy11a.Analyzers.TestGate.csproj",
        "src/Sy11a.Analyzers.Policy/Sy11a.Analyzers.Policy.csproj",
        "src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj",
        "src/Sy11a.Metrics/Sy11a.Metrics.csproj",
    ];

    // Both own source projects load neither own DLL (see Directory.Build.props), so
    // each is exempt for both; every other project still has to load them from a
    // trusted path.
    private static bool ProjectIsSourceOfRequiredDll(CheckState state, CompiledProject project, string fileName)
    {
        if (!state.SelfPolicy)
        {
            return false;
        }

        if (!IsOwnAnalyzerDll(fileName))
        {
            return false;
        }

        if (project.ProjectPath is null)
        {
            return false;
        }

        if (!state.Tracked.IsTracked(project.ProjectPath))
        {
            // Git tracking is unavailable or the file is not in the work tree: refuse
            // the exemption. TrackedFiles returns false from IsTracked in both cases
            // (the tracked set is empty when git is not available), so this single
            // check handles the unavailable-git case and the untracked-file case.
            return false;
        }

        foreach (string relative in _exemptInTreeProjectPaths)
        {
            string expected = PathHelper.CombineUnderRoot(state.RepositoryRoot, relative);
            if (PathHelper.PathsEqual(expected, project.ProjectPath))
            {
                return true;
            }
        }

        return false;
    }

    // Per M4 review 3 finding 7, plus M4 fix 12 finding 1: every project with the package
    // applied must record the required policy DLL among its own Analyzers collection,
    // loaded from a trusted location per PackageLocation. The disk-existence check (does
    // this DLL exist somewhere on the machine?) is gone: a foreign DLL written anywhere
    // under a path that survives symlink resolution would otherwise count, even though
    // the build never used it. The NetAnalyzers DLL is trusted under the SDK layout that
    // IsTrustedAnalyzerPath accepts (any path under the trust-validated NetCoreRoot);
    // the others trust themselves under the packages-root shape table.
    private static bool ProjectHasTrustedAnalyzerPath(CheckState state, CompiledProject project, string fileName)
    {
        foreach (string analyzerPath in project.Analyzers)
        {
            if (!string.Equals(Path.GetFileName(analyzerPath), fileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsOwnAnalyzerDll(fileName))
            {
                if (IsTrustedOwnAnalyzerFile(state, project, fileName, analyzerPath))
                {
                    return true;
                }
                continue;
            }

            if (PackageLocation.IsTrustedAnalyzerPath(state.Trust, analyzerPath, project, state.Inject))
            {
                return true;
            }
        }

        return false;
    }

    // The package's own dlls have their own trusted shapes: the cache folder at the
    // lockstep version, or (with --self-policy) the bin/obj output of the in-tree
    // project that builds them. YamlDotNet rides the same dispatch: the package's
    // own analyzers folder at the lockstep version is always trusted, and (with
    // --self-policy) the untracked bin/obj output of the in-tree Architecture
    // project is trusted (the architecture analyzer's three dlls sit in that one
    // folder so the VBCSCompiler resolves them under one assembly identity),
    // conditional on the YamlDotNet.dll AssemblyInformationalVersion matching the
    // pinned version. Extracted to keep ProjectHasTrustedAnalyzerPath under the
    // MA0051 length cap as the list grows. The caller gates the call on
    // IsOwnAnalyzerDll and treats a false return as a per-path `continue` so a
    // misplaced own dll is not salvaged by the third-party shape table.
    private static bool IsTrustedOwnAnalyzerFile(CheckState state, CompiledProject project, string fileName, string analyzerPath)
    {
        // #978: the five own-analyzer dlls are read from the one dll-name map
        // (PackageLocation.OwnAnalyzer.ByDllName), so this call shape exists once.
        if (PackageLocation.OwnAnalyzer.ByDllName.TryGetValue(fileName, out PackageLocation.OwnAnalyzer? own))
        {
            return PackageLocation.IsTrustedOwnAnalyzerPath(state.Trust, state.RepositoryRoot, state.SelfPolicy,
                state.Tracked, project, analyzerPath, own, state.Inject);
        }

        return fileName switch
        {
            _ when string.Equals(fileName, YamlDotNetDllName, StringComparison.OrdinalIgnoreCase) =>
                PackageLocation.IsTrustedYamlDotNetPath(state.Trust, state.RepositoryRoot, state.SelfPolicy, state.Tracked, project, analyzerPath, state.Inject),
            _ => false,
        };
    }

    // Per M4 review 2 should-fix 2: cross-check the lint-side SDK version (TrustRoots
    // .SdkVersion, from `dotnet --version` in the build's working directory) with
    // Sy11aSdkDirVersion (MSBuildBinPath's version, reserved). A mismatch means the
    // build is loading a different SDK than global.json + rollForward selected; emit
    // SY-SDK once at the repository root.
    private static bool CheckTrustSdkVersionMismatch(CheckState state, string? trustSdkVersion,
        IReadOnlyList<CompiledProject> projects,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        _ = state;
        if (string.IsNullOrEmpty(trustSdkVersion))
        {
            return false;
        }

        foreach (CompiledProject project in projects)
        {
            string? recordedSdk = PackageLocation.GetProperty(project, PackageLocation.Properties.SdkDirVersion);
            if (string.IsNullOrEmpty(recordedSdk))
            {
                continue;
            }

            if (!string.Equals(trustSdkVersion, recordedSdk, StringComparison.Ordinal))
            {
                string message = $"the build's MSBuild SDK is {UntrustedSpellingNote.Neutralise(recordedSdk)}; the lint-side dotnet --version reported {UntrustedSpellingNote.Neutralise(trustSdkVersion)}; pin the SDK the policy was audited against with rollForward latestPatch";
                ReportBuilder.AddRunLevelFinding(groups, SdkRuleId, Level, message,
                    GlobalJsonFileName, 1, 1);
                return true;
            }
        }

        return false;
    }

    // The SDK actually used by the build. MSBuildBinPath is reserved (cannot be
    // overridden) so the package's MSBuild is the source of truth; the targets emit it
    // as Sy11aSdkDirVersion. Fall back to NETCoreSdkVersion (which IS settable) only when
    // the targets did not produce it.
    private static void CheckProjectBand(CheckState state, IReadOnlyList<CompiledProject> projects,
        string auditedSdk, string auditedBand,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        foreach (CompiledProject project in projects)
        {
            string? sdk = PackageLocation.GetProperty(project, PackageLocation.Properties.SdkDirVersion)
                ?? PackageLocation.GetProperty(project, PackageLocation.Properties.NETCoreSdkVersion);
            if (string.IsNullOrEmpty(sdk))
            {
                EmitSdkBandFinding(state, project, "unknown", auditedSdk, auditedBand, groups);
                continue;
            }

            string? band = ExtractBand(sdk);
            if (string.IsNullOrEmpty(band))
            {
                EmitSdkBandFinding(state, project, sdk, auditedSdk, auditedBand, groups);
                continue;
            }

            if (!string.Equals(band, auditedBand, StringComparison.Ordinal))
            {
                EmitSdkBandFinding(state, project, sdk, auditedSdk, auditedBand, groups);
                return;
            }
        }
    }

    private static void EmitSdkBandFinding(CheckState state, CompiledProject project, string sdk,
        string auditedSdk, string auditedBand, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string displayPath = GlobalJsonDisplayPath(state.RepositoryRoot, project);
        string message = $"the project is built against SDK {UntrustedSpellingNote.Neutralise(sdk)}; the lint was audited against {auditedSdk} ({auditedBand})";
        ReportBuilder.AddRunLevelFinding(groups, SdkRuleId, Level, message, displayPath, 1, 1);
    }

    private static void EmitSdkBandToolProblem(Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        // Per M4 review 2 nit 5: a missing audited SDK is a build-time problem with the
        // lint, not a finding against the consumer. It cannot be reached today because
        // the Sy11a.Lint.csproj target raises an Error on an empty value, but if some
        // hand-edit ever produces one, the operator needs a tool problem (exit 2), not
        // a per-project finding (exit 1). ReportBuilder.Build adds the matching ToolProblem
        // to the report when the audited SDK is empty, so this fallback is only here for
        // the per-project band-mismatch path.
        ReportBuilder.AddRunLevelFinding(groups, SdkRuleId, Level,
            "the lint has no audited SDK version; sy11a-lint was not built correctly (rebuild sy11a-lint against the current package)", string.Empty, 1, 1);
    }

    private static string GlobalJsonDisplayPath(string repositoryRoot, CompiledProject project)
    {
        string? projectDir = project.ProjectPath is null ? null : Path.GetDirectoryName(project.ProjectPath);
        if (!string.IsNullOrEmpty(projectDir))
        {
            string? globalJson = FindNearestFile(projectDir, GlobalJsonFileName);
            if (globalJson is not null)
            {
                return PathHelper.MakeRepoRelative(globalJson, repositoryRoot);
            }
        }

        return PathHelper.MakeRepoRelative(repositoryRoot, repositoryRoot);
    }

    private static void ScanSdkPin(CheckState state, IReadOnlyList<CompiledProject> projects,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        HashSet<string> checkedPaths = [with(StringComparer.Ordinal)];
        bool emittedNoGlobalJson = false;
        foreach (CompiledProject project in projects)
        {
            string? projectPath = project.ProjectPath;
            if (string.IsNullOrEmpty(projectPath))
            {
                continue;
            }

            string? projectDir = Path.GetDirectoryName(projectPath);
            if (string.IsNullOrEmpty(projectDir))
            {
                continue;
            }

            string? globalJsonPath = FindNearestFile(projectDir, GlobalJsonFileName);
            if (globalJsonPath is null)
            {
                // Per M4 fix 3 finding 3: a project with no resolvable global.json is
                // SY-SDKPIN ("no global.json pins the SDK"). Emit once at the repository
                // root; subsequent projects with the same condition are silent.
                if (!emittedNoGlobalJson)
                {
                    EmitSdkPinRootMessage("no global.json pins the SDK", groups);
                    emittedNoGlobalJson = true;
                }

                continue;
            }

            if (!checkedPaths.Add(PathHelper.NormalizeAbsolute(globalJsonPath)))
            {
                continue;
            }

            ScanGlobalJsonAt(state, globalJsonPath, groups);
        }
    }

    private static void ScanGlobalJsonAt(CheckState state, string globalJsonPath,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string repoRel = PathHelper.MakeRepoRelative(globalJsonPath, state.RepositoryRoot);
        string text;
        try
        {
            text = File.ReadAllText(globalJsonPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EmitSdkPinMessage(state, globalJsonPath, $"{repoRel} cannot be read", groups);
            return;
        }

        JsonDocument parsed;
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            // Per M4 review 4 finding 8: AllowDuplicateProperties = false turns
            // duplicate keys into a JsonException, so a global.json with two
            // "version" / "paths" keys is SY-SDKPIN ("not valid JSON"); the
            // XmlDocument parser used elsewhere doesn't matter here because
            // System.Text.Json is the source of truth, and last-wins means
            // hostfxr could read a different paths[] than our check.
            JsonDocumentOptions options = new()
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
                AllowDuplicateProperties = false,
            };
            parsed = JsonDocument.Parse(bytes, options);
        }
        catch (JsonException)
        {
            EmitSdkPinMessage(state, globalJsonPath, $"{repoRel} is not valid JSON", groups);
            return;
        }

        using (parsed)
        {
            EvaluateGlobalJsonContent(state, globalJsonPath, repoRel, text, parsed, groups);
        }
    }

    private static void EvaluateGlobalJsonContent(CheckState state, string globalJsonPath, string repoRel,
        string text, JsonDocument parsed, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        _ = state;
        _ = globalJsonPath;
        string? version = TryReadString(parsed.RootElement, "sdk", "version");
        string? rollForward = TryReadString(parsed.RootElement, "sdk", "rollForward");
        JsonElement? rollForwardValue = TryReadValue(parsed.RootElement, "sdk", "rollForward");
        int versionLine = TryFindJsonLine(text, "\"version\"");
        int rollForwardLine = TryFindJsonLine(text, "\"rollForward\"");

        // Per M4 review 3 finding 8 + M4 review 4 finding 8: sdk.paths is the only way
        // (.NET 10) to make the build use a different SDK folder ("paths":
        // [".dotnet"]) whose contents can be forged without changing the reported
        // version. The exact literal ["$host$"] is the only allowed value; any
        // other JSON shape is reported. A duplicate property is caught upstream by
        // AllowDuplicateProperties = false.
        if (TryReadValue(parsed.RootElement, "sdk", "paths") is { } pathsValue
            && !IsHostOnlyPathsArray(pathsValue))
        {
            int pathsLine = TryFindJsonLine(text, "\"paths\"");
            EmitSdkPinMessage(state, globalJsonPath,
                $"{repoRel} sdk.paths overrides the host install; pin to [\"$host$\"] or remove the property",
                groups, line: pathsLine, column: 1);
            return;
        }

        if (string.IsNullOrEmpty(version))
        {
            EmitSdkPinMessage(state, globalJsonPath, $"{repoRel} has no sdk.version", groups,
                line: versionLine, column: 1);
            return;
        }

        // global.json's rollForward is case-insensitive per the SDK; only disable / patch /
        // latestPatch are auditable. Empty / missing = latestPatch (passes).
        string? auditedBand = string.IsNullOrEmpty(AuditedSdk.Version) ? null : ExtractBand(AuditedSdk.Version);
        string? projectBand = ExtractBand(version);
        if (auditedBand is not null && projectBand is not null
            && !string.Equals(projectBand, auditedBand, StringComparison.Ordinal))
        {
            EmitSdkPinMessage(state, globalJsonPath, $"{repoRel} sdk.version is {UntrustedSpellingNote.Neutralise(version)} (band {projectBand}); the audited band is {auditedBand} (from {AuditedSdk.Version})",
                groups, line: versionLine, column: 1);
            return;
        }

        if (rollForwardValue is { } rf && rf.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
        {
            EmitSdkPinMessage(state, globalJsonPath, $"{repoRel} rollForward must be a string", groups,
                line: rollForwardLine, column: 1);
            return;
        }

        if (!IsUnknownRollForward(rollForward))
        {
            return;
        }

        string message = $"{repoRel} rollForward is '{UntrustedSpellingNote.Neutralise(rollForward ?? string.Empty)}'; allowed values for the audited policy are disable, patch, latestPatch";
        ReportBuilder.AddRunLevelFinding(groups, SdkPinRuleId, Level, message, repoRel, rollForwardLine, 1);
    }


    private static bool IsUnknownRollForward(string? rollForward)
    {
        if (string.IsNullOrEmpty(rollForward))
        {
            return false;
        }

        return !string.Equals(rollForward, "disable", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(rollForward, "patch", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(rollForward, "latestPatch", StringComparison.OrdinalIgnoreCase);
    }

    // Per M4 review 3 finding 8: only the literal `["$host$"]` is allowed for sdk.paths.
    // Any other array (empty, missing, or naming a relative/absolute path) is treated as
    // an un-audited SDK install. The check is on the JSON value itself (case-insensitive
    // match for `$host$`).
    private static bool IsHostOnlyPathsArray(JsonElement pathsValue)
    {
        if (pathsValue.ValueKind is not JsonValueKind.Array)
        {
            return false;
        }

        int length = pathsValue.GetArrayLength();
        if (length is not 1)
        {
            return false;
        }

        JsonElement only = pathsValue[0];
        return only.ValueKind is JsonValueKind.String
            && string.Equals(only.GetString(), "$host$", StringComparison.Ordinal);
    }

    private static void EmitSdkPinMessage(CheckState state, string globalJsonPath, string message,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups, int line = 1, int column = 1)
    {
        string repoRel = PathHelper.MakeRepoRelative(globalJsonPath, state.RepositoryRoot);
        ReportBuilder.AddRunLevelFinding(groups, SdkPinRuleId, Level, message + "; pin the SDK the policy was audited against with rollForward latestPatch", repoRel, line, column);
    }

    // Per M4 fix 3 finding 3: when no global.json resolves from any project, emit one
    // SY-SDKPIN finding at the repository root, not at a synthetic per-project location.
    // The repoRel is the literal "global.json" against the root so the SARIF reader can
    // locate the file once a real one is added.
    private static void EmitSdkPinRootMessage(string message,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        ReportBuilder.AddRunLevelFinding(groups, SdkPinRuleId, Level,
            message + "; pin the SDK the policy was audited against with rollForward latestPatch",
            GlobalJsonFileName, 1, 1);
    }

    private static string? TryReadString(JsonElement root, string first, string second)
    {
        JsonElement? value = TryReadValue(root, first, second);
        if (value is null || value.Value.ValueKind is not JsonValueKind.String)
        {
            return null;
        }

        string? text = value.Value.GetString();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static JsonElement? TryReadValue(JsonElement root, string first, string second)
    {
        if (root.ValueKind is not JsonValueKind.Object
            || !root.TryGetProperty(first, out JsonElement child) || child.ValueKind is not JsonValueKind.Object
            || !child.TryGetProperty(second, out JsonElement value))
        {
            return null;
        }

        return value;
    }

    private static int TryFindJsonLine(string text, string needle)
    {
        int idx = text.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0)
        {
            return 1;
        }

        int line = 1;
        for (int i = 0; i < idx; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static string? FindNearestFile(string startDirectory, string fileName)
    {
        string? cursor = startDirectory;
        while (!string.IsNullOrEmpty(cursor))
        {
            string candidate = Path.Combine(cursor, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            string? parent = Path.GetDirectoryName(cursor);
            if (string.Equals(parent, cursor, StringComparison.Ordinal))
            {
                return null;
            }

            cursor = parent;
        }

        return null;
    }

    private static string? ExtractBand(string sdkVersion)
    {
        Match match = SdkBandRegex.Match(sdkVersion);
        return match.Success ? match.Value : null;
    }

    private static string? FindNearestDirectoryPackagesProps(string repositoryRoot, CompiledProject project)
    {
        string? projectPath = project.ProjectPath;
        if (string.IsNullOrEmpty(projectPath))
        {
            return null;
        }

        string? cursor = Path.GetDirectoryName(projectPath);
        while (!string.IsNullOrEmpty(cursor))
        {
            string candidate = Path.Combine(cursor, RepoConfigFileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            string? parent = Path.GetDirectoryName(cursor);
            if (string.Equals(parent, cursor, StringComparison.Ordinal))
            {
                break;
            }

            cursor = parent;
        }

        return string.IsNullOrEmpty(repositoryRoot) ? null : Path.Combine(repositoryRoot, RepoConfigFileName);
    }

    private static bool TryFindCentralOverrideLine(CheckState state, CompiledProject project,
        BypassFileCache cache, out string file, out int line, out int column)
    {
        if (project.ProjectPath is not null)
        {
            string? projectDir = Path.GetDirectoryName(project.ProjectPath);
            if (!string.IsNullOrEmpty(projectDir))
            {
                foreach (string candidate in AncestorDirectoryPackagesProps(state.RepositoryRoot, projectDir))
                {
                    if (TryFindCentralOverrideInFile(candidate, cache, out file, out line, out column))
                    {
                        return true;
                    }
                }
            }
        }

        foreach (string candidate in cache.GetBuildFiles())
        {
            if (TryFindCentralOverrideInFile(candidate, cache, out file, out line, out column))
            {
                return true;
            }
        }

        file = string.Empty;
        line = 1;
        column = 1;
        return false;
    }

    private static bool TryFindCentralOverrideInFile(string candidate, BypassFileCache cache,
        out string file, out int line, out int column)
    {
        BuildFileIndex index = cache.GetBuildFileIndex(candidate);
        if (!index.ElementOpens.TryGetValue(CentralOverrideElement, out IReadOnlyList<(int Line, int Column)>? opens))
        {
            file = string.Empty;
            line = 1;
            column = 1;
            return false;
        }

        // Every element is read, a second one on the same line too: MSBuild
        // lets the last one win, so a "false" first on the line must not hide
        // the "true" after it. Its value is the one MSBuild evaluates
        // (ElementTextReader), compared untrimmed, as the recorder keeps it and
        // MSBuild compares it (#1246 ruling 3); only an exact "false" locks the
        // central version, so a padded false, a raw value (text then CDATA) and
        // an unknown one (null) are anchored.
        foreach ((int openLine, int openColumn) in opens)
        {
            string? elementText = BuildFileScanner.ExtractElementText(cache, candidate, openLine - 1, openColumn,
                CentralOverrideElement);
            if (elementText is not null
                && string.Equals(elementText, "false", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            file = candidate;
            line = openLine;
            column = 5;
            return true;
        }

        file = string.Empty;
        line = 1;
        column = 1;
        return false;
    }

    private static IEnumerable<string> AncestorDirectoryPackagesProps(string repositoryRoot, string startDirectory)
    {
        string? cursor = startDirectory;
        while (!string.IsNullOrEmpty(cursor))
        {
            string candidate = Path.Combine(cursor, RepoConfigFileName);
            if (File.Exists(candidate))
            {
                yield return candidate;
            }

            if (string.Equals(cursor, repositoryRoot, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }

            string? parent = Path.GetDirectoryName(cursor);
            if (string.Equals(parent, cursor, StringComparison.Ordinal))
            {
                yield break;
            }

            cursor = parent;
        }
    }

    // The anchor search of the VersionOverride finding (#1283 minor 8): the
    // build files in the project's ancestor directories first, then every
    // other build file, each contributing every matching element it holds, in
    // the reader's document order, as a line range (opus-fix-mb34 MC1). The
    // list is empty when nothing matched.
    private static List<(string File, int StartLine, int StartColumn, int EndLine, int EndColumn)> CollectPackageReferenceVersionOverrideLines(
        CheckState state, CompiledProject project, BypassFileCache cache)
    {
        List<string> ordered = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string directory in ProjectDirectoryChain(state, project))
        {
            CollectNearestBuildFiles(cache, directory, ordered, seen);
        }

        List<(string File, int StartLine, int StartColumn, int EndLine, int EndColumn)> anchors = [];
        foreach (string candidate in ordered)
        {
            AddPackageReferenceVersionOverrideAnchors(candidate, cache, anchors);
        }

        foreach (string candidate in cache.GetBuildFiles())
        {
            if (!seen.Contains(candidate))
            {
                AddPackageReferenceVersionOverrideAnchors(candidate, cache, anchors);
            }
        }

        return anchors;
    }

    private static void CollectNearestBuildFiles(BypassFileCache cache, string projectDir, List<string> ordered, HashSet<string> seen)
    {
        foreach (string candidate in cache.GetBuildFiles())
        {
            if (!IsUnderOrEqual(candidate, projectDir)
                && !string.Equals(Path.GetDirectoryName(candidate), projectDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (seen.Add(candidate))
            {
                ordered.Add(candidate);
            }
        }
    }

    private static void AddPackageReferenceVersionOverrideAnchors(string candidate, BypassFileCache cache,
        List<(string File, int StartLine, int StartColumn, int EndLine, int EndColumn)> anchors)
    {
        foreach (PackageReferenceVersionOverride match in VersionOverrideFileReader.Read(candidate, cache))
        {
            anchors.Add((candidate, match.StartLine, match.StartColumn, match.EndLine, match.EndColumn));
        }
    }

    private static bool IsUnderOrEqual(string filePath, string directory)
    {
        string normalizedFile = PathHelper.NormalizeAbsolute(filePath);
        string normalizedDir = PathHelper.NormalizeAbsolute(directory);
        if (!normalizedDir.EndsWith('/', StringComparison.Ordinal))
        {
            normalizedDir += "/";
        }

        return normalizedFile.StartsWith(normalizedDir, TrustRoots.PathComparison);
    }

    // The value of the attribute in the text: its name as a whole word,
    // whitespace allowed around the `=` (#1246; XML allows it, a line break
    // included), and the value in either quote. The walk skips every quoted
    // value, so attribute-like text inside another attribute's value
    // (`Condition=" VersionOverride='' "`, `Label="Include='X'"`) is not read
    // as the attribute. A quote that never closes ends the walk.
    private static string? TryReadAttribute(string text, string attribute)
    {
        int at = 0;
        while (at < text.Length)
        {
            char c = text[at];
            if (c is '"' or '\'')
            {
                int close = text.IndexOf(c, at + 1, StringComparison.Ordinal);
                if (close < 0)
                {
                    return null;
                }

                at = close + 1;
                continue;
            }

            if ((at is 0 || char.IsWhiteSpace(text[at - 1]))
                && string.Compare(text, at, attribute, 0, attribute.Length, StringComparison.OrdinalIgnoreCase) is 0)
            {
                int equals = SkipWhitespace(text, at + attribute.Length);
                if (equals < text.Length && text[equals] == '=')
                {
                    return ReadQuotedValue(text, SkipWhitespace(text, equals + 1));
                }
            }

            at++;
        }

        return null;
    }

    private static int SkipWhitespace(string text, int at)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at]))
        {
            at++;
        }

        return at;
    }

    // The quoted value that starts at `valueStart`; null when no quoted
    // value starts there or it never ends.
    private static string? ReadQuotedValue(string text, int valueStart)
    {
        if (valueStart >= text.Length)
        {
            return null;
        }

        char quote = text[valueStart];
        if (quote is not '"' and not '\'')
        {
            return null;
        }

        int valueEnd = text.IndexOf(quote, valueStart + 1, StringComparison.Ordinal);
        return valueEnd < 0 ? null : text[(valueStart + 1)..valueEnd];
    }

    private sealed class VersionOverrideFileReader : IBuildFileTokenSink
    {
        private const string VersionOverrideChildName = "VersionOverride";

        private readonly BuildFileMarkerScanner _scanner;
        private readonly List<VersionOverrideElement> _elements = [];
        private readonly List<PackageReferenceVersionOverride> _matches = [];
        private VersionOverrideTag? _tag;
        private string _line = string.Empty;
        private int _lineNumber;
        private int _tagLineStart;
        private int _tagColumnStart;

        private VersionOverrideFileReader() => _scanner = new(this);

        public static IReadOnlyList<PackageReferenceVersionOverride> Read(string path, BypassFileCache cache)
        {
            VersionOverrideFileReader reader = new();
            for (int lineIndex = 0; ; lineIndex++)
            {
                string? line = cache.GetBuildFileLine(path, lineIndex);
                if (line is null)
                {
                    break;
                }

                reader.BeginLine(line, lineIndex + 1);
                reader._scanner.ScanLine(line, 0);
            }

            return reader._matches;
        }

        public void OnMarker(ElementMarker marker)
        {
            if (marker.IsClose)
            {
                CloseElement(marker.Name);
                return;
            }

            // #1283 MB3: no abandonment rule - the owner of a closing child is
            // its XML parent, so a same-name metadata child (MSBuild accepts
            // metadata named after the item type) must not push the anchor out
            // to the enclosing ItemGroup.
            VersionOverrideElement element = new(marker.Name, _lineNumber, marker.Column);
            _elements.Add(element);
            _tag = new(new StringBuilder(_line[(marker.Column - 1)..]), element);
            _tagLineStart = 0;
            _tagColumnStart = marker.Column - 1;
        }

        public void OnToken(BuildFileToken token, int end)
        {
            switch (token)
            {
                case BuildFileToken.OpenTagEnd:
                case BuildFileToken.SelfClosingTagEnd:
                    {
                        CompleteTag(end, token is BuildFileToken.SelfClosingTagEnd);
                        break;
                    }
                case BuildFileToken.BrokenTag:
                    {
                        BreakTag();
                        break;
                    }
            }
        }

        public void OnChars(string line, int start, int end, bool cdata)
        {
            _ = cdata;
            VersionOverrideElement? owner = FindVersionOverrideOwner();
            if (owner is null)
            {
                return;
            }

            _ = owner.Text.Append(line, start, end - start);
        }

        private void BeginLine(string line, int lineNumber)
        {
            _line = line;
            _lineNumber = lineNumber;
            ContinueTag(line);
            VersionOverrideElement? owner = FindVersionOverrideOwner();
            _ = owner?.Text.Append('\n');
        }

        private void ContinueTag(string line)
        {
            if (_tag is null)
            {
                return;
            }

            _ = _tag.Text.Append('\n');
            _tagLineStart = _tag.Text.Length;
            _tagColumnStart = 0;
            _ = _tag.Text.Append(line);
        }

        private void CompleteTag(int end, bool selfClosing)
        {
            VersionOverrideTag? tag = _tag;
            _tag = null;
            if (tag is null)
            {
                return;
            }

            int length = Math.Min(_tagLineStart + end - _tagColumnStart, tag.Text.Length);
            string raw = tag.Text.ToString(0, length);
            VersionOverrideElement element = tag.Element;
            element.OpenEnded = true;
            ReadPackageAttributes(element, raw);
            if (selfClosing)
            {
                RemoveElement(element);
            }

            ConsiderPackage(element);
        }

        // #1283 MB2: the attributes are read for every element, not only a
        // PackageReference - the evaluated PackageReference can carry a
        // VersionOverride spelled on another item type (a
        // GlobalPackageReference the SDK copies into a PackageReference at
        // evaluation, a private item a `<PackageReference Include="@(_X)"/>`
        // copies its metadata from), so the element name cannot clear a
        // spelling.
        private static void ReadPackageAttributes(VersionOverrideElement element, string raw)
        {
            element.Include = TryReadAttribute(raw, "Include") ?? TryReadAttribute(raw, "Update");
            // #1283 M1: an empty attribute (`VersionOverride=""`) is unset, as an
            // empty child element is - MSBuild's rule is that the last spelling
            // wins and an empty one clears the value, and this reader treating
            // an empty spelling as unset cannot hide a set one, so an empty
            // attribute must not keep a later non-empty child from taking the
            // value.
            string? versionOverride = TryReadAttribute(raw, "VersionOverride");
            element.VersionOverride = versionOverride is { Length: > 0 } ? versionOverride : null;
        }

        private void BreakTag()
        {
            VersionOverrideTag? tag = _tag;
            _tag = null;
            if (tag is null)
            {
                return;
            }

            RemoveElement(tag.Element);
        }

        private void CloseElement(string name)
        {
            int at = -1;
            for (int i = _elements.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_elements[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    at = i;
                    break;
                }
            }

            if (at < 0)
            {
                return;
            }

            VersionOverrideElement element = _elements[at];
            FinishClosedVersionOverride(element);
            _elements.RemoveAt(at);
        }

        private void FinishClosedVersionOverride(VersionOverrideElement element)
        {
            if (!element.OpenEnded
                || !string.Equals(element.Name, VersionOverrideChildName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            FinishVersionOverride(element);
        }

        // #1283 M1: an empty child (`<VersionOverride></VersionOverride>` on one
        // line or across two) is unset - MSBuild's rule is that the last
        // spelling wins and an empty one clears the value, and this reader
        // treating an empty spelling as unset cannot hide a set one: the empty
        // child sets no value and a later non-empty child can still take
        // the value (also after an attribute spelled empty, which
        // ReadPackageAttributes leaves unset; an earlier non-empty spelling
        // the reader keeps is at most an extra anchor, and the evaluated
        // check does not fire when the effective value is empty). A non-empty
        // child closes after the open tag's attributes, so it always holds
        // the effective value, overwrites whatever came before, and moves
        // the anchor's end line to its own closing line (opus-fix-mb34 MC1).
        private void FinishVersionOverride(VersionOverrideElement element)
        {
            VersionOverrideElement? owner = FindPackageOwner(element);
            if (owner is null)
            {
                return;
            }

            string value = element.Text.ToString().Trim();
            if (value.Length is 0)
            {
                return;
            }

            owner.VersionOverride = value;
            ConsiderPackage(owner);
        }

        // #1283 minor 8: every element that spells a non-empty VersionOverride
        // anchors a match, not only the first - an older, unchanged,
        // conditioned-off spelling earlier in the file must not hide a new one
        // on a changed line (the same rule NoWarn follows).
        // #1283 MA1/MB2 and opus-fix-mb34 MC2: the compare fails closed, it
        // reads every element type, and it judges no package name at all -
        // a transform can copy the pin onto the evaluated PackageReference
        // from a source item of any type, including a PackageReference whose
        // Include is a plain other-package literal
        // (`<PackageReference Include="@(PackageReference->'%(Pin)')"/>` with
        // `Pin` metadata), and resolving the item types a transform names
        // would follow `$(` expansion, entities and transforms of transforms,
        // which is not fail closed. Every non-empty VersionOverride spelling
        // anchors, whatever the element; the cost is an extra anchor only
        // when the evaluated pin already fires.
        // #1283 minor 2: `@(`, `$(` or `&` in Include/Update is a possible
        // copy on ANY element (MSBuild expands properties before it parses
        // item references, and XML decodes an entity before MSBuild reads the
        // value), so such an element anchors when the pin fires even without
        // a VersionOverride of its own.
        // opus-fix-mb34 MC1: the anchor is a line range, from the owner
        // element's open line to the line this reader picks the value up on
        // (`_lineNumber` now: the open tag's end line for an attribute or a
        // copy, the child's closing line for a child), so a new VersionOverride
        // line or attribute continuation line inside an existing element
        // falls inside the range and the changed-line check sees it.
        private void ConsiderPackage(VersionOverrideElement element)
        {
            if (!MayCopyItems(element.Include) && string.IsNullOrEmpty(element.VersionOverride))
            {
                return;
            }

            _matches.Add(new(element.OpenLine, element.OpenColumn, _lineNumber, element.OpenColumn));
        }

        // #1283 minor 2: whether an Include/Update spelling may copy other
        // items' metadata at evaluation: a literal item reference (`@(`), a
        // property whose expansion can hold one (`$(`) or an entity that can
        // spell either once XML decodes it (`&`). Any element can be the
        // copy's source, not only a PackageReference. opus-fix-mb34 MC2:
        // with no package-name check left, this is the only Include/Update
        // test the reader makes.
        private static bool MayCopyItems(string? include)
        {
            return include?.Contains("@(", StringComparison.Ordinal) is true
                || include?.Contains("$(", StringComparison.Ordinal) is true
                || include?.Contains('&', StringComparison.Ordinal) is true;
        }

        private VersionOverrideElement? FindVersionOverrideOwner()
        {
            for (int i = _elements.Count - 1; i >= 0; i--)
            {
                VersionOverrideElement element = _elements[i];
                if (element.OpenEnded
                    && string.Equals(element.Name, VersionOverrideChildName, StringComparison.OrdinalIgnoreCase))
                {
                    return element;
                }
            }

            return null;
        }

        // #1283 MB2: the owner is any open element, not only a
        // PackageReference - a VersionOverride child under another item type
        // (a GlobalPackageReference, an ItemDefinitionGroup default on a
        // private item an `@(...)` reference copies) reaches the evaluated
        // PackageReference the same way.
        // #1283 MB3: the owner of a closing VersionOverride child is its XML
        // parent, the element directly below the child on _elements - MSBuild
        // accepts metadata named after the item type, so a same-name child
        // (`<PackageReference><PackageReference /><VersionOverride>...`) and
        // an item type named VersionOverride itself must leave the anchor on
        // the enclosing item, not on the ItemGroup. No skip by name and no
        // abandonment rule: abandonment has no role in well-formed XML, and
        // malformed XML does not evaluate, so no pin fires there.
        private VersionOverrideElement? FindPackageOwner(VersionOverrideElement child)
        {
            int at = _elements.IndexOf(child);
            return at > 0 ? _elements[at - 1] : null;
        }

        private void RemoveElement(VersionOverrideElement element)
        {
            int at = _elements.IndexOf(element);
            if (at < 0)
            {
                return;
            }

            _elements.RemoveAt(at);
        }

        private sealed class VersionOverrideElement
        {
            public VersionOverrideElement(string name, int openLine, int openColumn)
            {
                Name = name;
                OpenLine = openLine;
                OpenColumn = openColumn;
            }

            public string Name { get; }
            public int OpenLine { get; }
            public int OpenColumn { get; }
            public bool OpenEnded { get; set; }
            public string? Include { get; set; }
            public string? VersionOverride { get; set; }
            public StringBuilder Text { get; } = new();
        }

        private sealed class VersionOverrideTag
        {
            public VersionOverrideTag(StringBuilder text, VersionOverrideElement element)
            {
                Text = text;
                Element = element;
            }

            public StringBuilder Text { get; }
            public VersionOverrideElement Element { get; }
        }
    }

    // One anchor of the VersionOverride finding: a line range, from the owner
    // element's open line to the line the reader picks the value up on
    // (opus-fix-mb34 MC1).
    private sealed record PackageReferenceVersionOverride(int StartLine, int StartColumn, int EndLine, int EndColumn);
}
