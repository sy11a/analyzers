using System.Text.RegularExpressions;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// Parses editorconfig and globalconfig files with the same grammar Microsoft.CodeAnalysis
// uses in AnalyzerConfigParser (roslyn/src/Compilers/Core/Portable/SourceGeneration/EditorConfig/
// AnalyzerConfigParser.cs). Per line:
//   section header: ^\s*\[(([^#;]|\\#|\;)+)\]\s*([#;].*)?$
//   property:      ^\s*([\w\.\-_]+)\s*[=:]\s*(.*?)\s*([#;].*)?$
// A line whose first non-blank char is `#` or `;` is a comment.
internal static partial class ConfigFileScanner
{
    private const string SeverityRuleId = "SY-SEVERITY";
    private const string BuildPropRuleId = "SY-BUILDPROP";
    private const string GeneratedRuleId = "SY-GENERATED";
    private const string DotnetDiagnosticPrefix = "dotnet_diagnostic.";
    private const string DotnetBuildPropertyPrefix = "build_property.";
    private const string DotnetBuildMetadataPrefix = "build_metadata.";
    private const string IsGlobalKey = "is_global";
    private const string DotnetAnalyzerPrefix = "dotnet_analyzer_diagnostic";
    private const string GlobalLevelKey = "global_level";
    private const string SeveritySuffix = ".severity";
    private const string GeneratedKey = "generated_code";
    private const string CategoryPrefix = "category-";

    // The editorconfig keys the SYT analyzers read the test-tier inputs and the
    // test-project shape facts from (case 0002). Only the project's own SDK-generated
    // editorconfig may carry them: it is written by GenerateMSBuildEditorConfigFileCore
    // from the values MSBuild recorded, while any other config file is a
    // consumer-controlled spoof that can hide a test project from SYT0001, lie about a
    // tier to SYT0002, or feed SYT0003-SYT0006 and SYT0009 forged shape facts. Which
    // file that is, is not decided here by name and folder any more: the manifest
    // records the exact path (sy11a-lint.targets, from $(GeneratedMSBuildEditorConfigFile)) and
    // RepositoryChecks verifies the file's content against the recorded values, so
    // this scanner exempts only that exact file.
    private static readonly string[] _tierInputKeys =
    [
        "build_property.Sy11aTestTier",
        "build_property.IsTestProject",
        "build_property.IsTestingPlatformApplication",
        "build_property.Sy11aShapeComputed",
        "build_property.Sy11aShapeHasXunit3",
        "build_property.Sy11aShapeXunit3Inline",
        "build_property.Sy11aShapeXunit3Version",
        "build_property.Sy11aShapeTargetFrameworks",
        "build_property.Sy11aShapeReferenceTargetFrameworks",
        "build_property.Sy11aShapeMtpProperties",
        "build_property.Sy11aShapeHasCoverletMtp",
        "build_property.Sy11aShapeCoverletMtpInline",
        "build_property.Sy11aShapeCoverletMtpVersion",
        // 0006 R-052: only the profile-mode inject sets the signal.
        "build_property.Sy11aProfileMode",
    ];

    // The section grammar, copied unchanged from Roslyn's AnalyzerConfigParser, so
    // the lint accepts exactly what the compiler accepts: `\\#` in the verbatim
    // string is the regex escape of `#`, so a section name carries `#` only as `\#`,
    // while `\;` is just an escaped `;` and a raw `;` is accepted. The SDK's
    // GenerateMSBuildEditorConfigFile writes `[<full path>]` unescaped, so an item
    // path containing `#` (a `C#` folder) yields a header this grammar rejects -
    // Roslyn rejects the same line, so the lint is no stricter than the compiler
    // there; CollectGlobalValues still reports such a line as foreign on the
    // recorded generated editorconfig, which fails closed.
    [GeneratedRegex(@"^\s*\[(?<name>(?:[^#;]|\\#|\;)+)\]\s*(?:[#;].*)?$", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex SectionHeaderRegex { get; }

    [GeneratedRegex(@"^\s*(?<key>[\w\.\-_]+)\s*[=:]\s*(?<value>.*?)\s*(?:[#;].*)?$", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex PropertyRegex { get; }

    public static void Scan(CheckState state, CompiledProject project,
        RuleCatalog catalog, BypassFileCache cache,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        // The gated-severity exemption needs the policy file's section-less keys and
        // its `global_level` once per project, so every file's line evaluation can
        // look them up without re-reading the policy. Null when no trusted policy
        // file qualifies (none is global with an explicit level); in that case no
        // consumer file ever gets the exemption.
        Dictionary<string, PolicyEntry>? policyEntries = CollectPolicyEntries(state, project, cache);

        string gitUnder = Path.Combine(state.RepositoryRoot, ".git");
        foreach (string file in project.ConfigFiles)
        {
            if (IsHandledBeforeScan(state, project, file, gitUnder, groups))
            {
                continue;
            }

            string[] lines = cache.GetLines(file);
            if (lines.Length is 0)
            {
                continue;
            }

            GlobalHeader fileHeader = ParseGlobalHeader(lines);

            // Per maintainer 2026-10-17 (plan-step2 Decisions): resolve the inject
            // file once per file (the scan loops over `lines`). The file is the
            // gate's own globalconfig only when BOTH the resolved path equals the
            // resolved InjectGlobalConfigPath AND the SHA-256 (the snapshot's when the
            // scan filled one, else the disk's) matches the carried hash; a file at another path with the same name or an
            // altered file with the same hash is never exempt.
            bool isInjectGlobalConfig = IsTrustedInjectGlobalConfig(state, project, file);

            // The per-line predicate reads the arch-owned id list once per file.
            // The list is null outside profile mode (no InjectPolicy); the
            // predicate below treats null/empty as "no exemption possible".
            IReadOnlyList<string>? archOwnedIds = state.Inject?.ArchOwnedIds;

            // The section-less / section state for this file. A `[...]` header switches
            // every later line to "in a section" and stays there; the gated-severity
            // exemption is section-less only because Roslyn applies a global config's
            // section entries on top of its section-less ones regardless of the
            // consumers' `global_level`.
            bool inSection = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string rawLine = lines[i];
                if (TryConsumeSectionHeader(rawLine, ref inSection))
                {
                    continue;
                }

                EvaluateConfigLine(file, rawLine, i + 1, catalog, state, project, groups,
                    fileHeader, policyEntries, inSection, isInjectGlobalConfig, archOwnedIds);
            }
        }
    }

    // The per-file prelude of Scan's loop: true when the file is handled and
    // the loop must move on without scanning it. The order matters: an
    // untrusted spelling is reported before any skip or exemption, so neither
    // the `.git` skip nor a package exemption can hide a config whose file the
    // gate cannot attribute.
    private static bool IsHandledBeforeScan(CheckState state, CompiledProject project, string file,
        string gitUnder, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        // #867: the intake kept this config's raw spelling, so the gate
        // cannot tell which file the compiler opened; report it and never
        // scan the lexical file in its place (fail closed). A probe with the
        // SDK 9.0.115 csc (`/analyzerconfig:<d>/lnk/../x.editorconfig`, `lnk`
        // a folder link) showed that Roslyn opens the lexical file
        // (`<d>/x.editorconfig`), not the one behind the link. The refusal stands
        // regardless: another compiler or version may resolve it the other way.
        // It runs before the `.git` skip: a lexical path under `.git` may be
        // a link that leads out of it, so that skip is no excuse either.
        if (project.RawConfigSpellings.TryGetValue(file, out string? rawSpelling)
            && PathHelper.TryFindUntrustedSpelling(rawSpelling, out UntrustedSpelling reason))
        {
            EmitUnscannedConfigFinding(groups, state, project, file, rawSpelling, reason);
            return true;
        }

        if (PathHelper.IsUnder(file, gitUnder))
        {
            return true;
        }

        return IsExemptConfigFile(state, project, file);
    }

    // True when the line is a section header (the same trimmed text EvaluateConfigLine
    // matches against). Comment lines starting with `#` or `;` are not headers. On a
    // header, `inSection` is flipped to true and every later line of this file is
    // considered inside a section by EvaluateProperty.
    private static bool TryConsumeSectionHeader(string rawLine, ref bool inSection)
    {
        int first = IndexOfFirstNonBlank(rawLine);
        if (first < 0 || rawLine[first] is '#' or ';')
        {
            return false;
        }

        string trimmed = rawLine[first..].TrimEnd();
        if (!SectionHeaderRegex.IsMatch(trimmed))
        {
            return false;
        }

        inSection = true;
        return true;
    }

    // One key the trusted package policy file sets in its section-less part, together
    // with the policy file's `global_level` P. The exemption compares the key case-
    // insensitively (the map uses Roslyn's comparer) and treats P > L together with a
    // non-weakening value as "the policy wins for this key".
    private readonly record struct PolicyEntry(int Level, string Value);

    // The section-less part of a config file: whether it sets `is_global = true` (the
    // lint's rule, the one that decides a file is global) and whether it sets an
    // explicit `global_level` (a global config without one: Roslyn's default for a
    // user global config is 100, but the lint does not lean on that default and treats
    // the absence as "no exemption" to keep the gate strict).
    private readonly record struct GlobalHeader(bool IsGlobal, bool HasExplicitLevel, int Level);

    // Reads `is_global` and `global_level` from the section-less part only: it stops
    // at the first `[...]` section header and ignores anything that is not a property
    // line. `global_level` is recorded only when its value parses as an integer in
    // the invariant culture; a malformed value keeps `HasExplicitLevel = false` so
    // the exemption never fires by accident.
    private static GlobalHeader ParseGlobalHeader(string[] lines)
    {
        bool isGlobal = false;
        bool hasLevel = false;
        int level = 0;
        foreach (string raw in lines)
        {
            int first = IndexOfFirstNonBlank(raw);
            if (first < 0 || raw[first] is '#' or ';')
            {
                continue;
            }

            string trimmed = raw[first..].TrimEnd();
            if (SectionHeaderRegex.IsMatch(trimmed))
            {
                break;
            }

            Match property = PropertyRegex.Match(trimmed);
            if (!property.Success)
            {
                continue;
            }

            string key = property.Groups["key"].Value;
            string value = property.Groups["value"].Value.Trim();
            if (string.Equals(key, IsGlobalKey, StringComparison.OrdinalIgnoreCase))
            {
                isGlobal = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
            }
            else if (string.Equals(key, GlobalLevelKey, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(value, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int parsed))
            {
                hasLevel = true;
                level = parsed;
            }
        }

        return new GlobalHeader(isGlobal, hasLevel, level);
    }

    // The key → (level, value) pairs every trusted package policy file (`IsPackageFile`
    // accepted) sets in its section-less part, when that file is itself a global
    // config with an explicit `global_level`. The map is used as a lookup in
    // `EvaluateProperty` for the gated-severity exemption; null means no such policy
    // file qualifies for this project, so no consumer file can be exempt.
    private static Dictionary<string, PolicyEntry>? CollectPolicyEntries(
        CheckState state, CompiledProject project, BypassFileCache cache)
    {
        Dictionary<string, PolicyEntry>? entries = null;
        foreach (string file in project.ConfigFiles)
        {
            if (!PackageLocation.IsPackageFile(state.Trust, state.RepositoryRoot, state.SelfPolicy,
                project, file, state.Inject, state.ConfigFiles))
            {
                continue;
            }

            string[] lines = cache.GetLines(file);
            if (lines.Length is 0)
            {
                continue;
            }

            GlobalHeader header = ParseGlobalHeader(lines);
            if (!header.IsGlobal || !header.HasExplicitLevel)
            {
                continue;
            }

            entries = AddSectionLessEntries(lines, header.Level, entries);
        }

        return entries;
    }

    // Walks the section-less part of `lines`, recording every property under its key at the policy file's level.
    private static Dictionary<string, PolicyEntry>? AddSectionLessEntries(string[] lines, int level,
        Dictionary<string, PolicyEntry>? entries)
    {
        foreach (string raw in lines)
        {
            int first = IndexOfFirstNonBlank(raw);
            if (first < 0 || raw[first] is '#' or ';')
            {
                continue;
            }

            string trimmed = raw[first..].TrimEnd();
            if (SectionHeaderRegex.IsMatch(trimmed))
            {
                break;
            }

            Match property = PropertyRegex.Match(trimmed);
            if (!property.Success)
            {
                continue;
            }

            entries ??= [with(StringComparer.OrdinalIgnoreCase)];
            entries[property.Groups["key"].Value] =
                new PolicyEntry(level, property.Groups["value"].Value.Trim());
        }

        return entries;
    }

    private static void EvaluateConfigLine(string file, string rawLine, int lineNumber,
        RuleCatalog catalog, CheckState state, CompiledProject project,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        GlobalHeader fileHeader, Dictionary<string, PolicyEntry>? policyEntries,
        bool inSection, bool isInjectGlobalConfig, IReadOnlyList<string>? archOwnedIds)
    {
        int first = IndexOfFirstNonBlank(rawLine);
        if (first < 0 || rawLine[first] is '#' or ';')
        {
            return;
        }

        string trimmed = rawLine[first..].TrimEnd();
        if (SectionHeaderRegex.IsMatch(trimmed))
        {
            return;
        }

        Match property = PropertyRegex.Match(trimmed);
        if (!property.Success)
        {
            return;
        }

        string key = property.Groups["key"].Value;
        Group valueGroup = property.Groups["value"];
        string value = valueGroup.Value;
        string text = trimmed[..(valueGroup.Index + valueGroup.Length)].TrimEnd();
        EvaluateProperty(file, lineNumber, state, project, catalog, groups, key, value, text,
            fileHeader, policyEntries, inSection, isInjectGlobalConfig, archOwnedIds);
    }

    private static void EvaluateProperty(
        string file, int lineNumber, CheckState state, CompiledProject project,
        RuleCatalog catalog, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        string key, string value, string trimmedLine,
        GlobalHeader fileHeader, Dictionary<string, PolicyEntry>? policyEntries,
        bool inSection, bool isInjectGlobalConfig, IReadOnlyList<string>? archOwnedIds)
    {
        if (IsTierInputKey(key) && !IsOwnGeneratedEditorConfig(project, file))
        {
            EmitTierInputFinding(groups, state, project, file, lineNumber, key, trimmedLine);
            return;
        }

        // R-038 (#121): the generated_code check, separate for length.
        if (string.Equals(key, GeneratedKey, StringComparison.OrdinalIgnoreCase)
            && !IsOwnGeneratedCodeConfig(project, file))
        {
            EmitGeneratedCodeFinding(groups, state, project, file, lineNumber, value, trimmedLine);
            return;
        }

        if (TryExtractGatedDiagnosticId(key, out string gatedId) && catalog.IsGated(gatedId))
        {
            EmitGatedSeverityFinding(groups, state, project, file, lineNumber, key, value, trimmedLine,
                fileHeader, policyEntries, inSection, gatedId, isInjectGlobalConfig, archOwnedIds);
            return;
        }

        EmitAnalyzerSeverityIfWeakening(groups, state, project, file, lineNumber, key, value, trimmedLine);
    }

    // The two-line branch for `dotnet_analyzer_diagnostic.severity = <weakening>`
    // outside a section - kept out of EvaluateProperty so the method body stays
    // flat. The four branches in EvaluateProperty (tier input, generated_code,
    // gated severity, analyzer severity) each see a single `if` + `return`, which
    // satisfies RCS1208.
    private static void EmitAnalyzerSeverityIfWeakening(
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        CheckState state, CompiledProject project, string file, int lineNumber,
        string key, string value, string trimmedLine)
    {
        if (!IsAnalyzerSeverityKey(key) || !IsSeverityWeakening(value))
        {
            return;
        }

        EmitAnalyzerSeverityFinding(groups, state, project, file, lineNumber, trimmedLine);
    }

    // The one finding shape of this scanner: the rule id, the message, the file
    // and the line the finding points at (the column is always 1). Every
    // Emit*Finding below builds its own message and hands it to this one call.
    private static void EmitFinding(
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        CheckState state, CompiledProject project, string file, int lineNumber,
        string ruleId, string message)
        => BypassScanner.AddFinding(groups, ruleId, message, state.RepositoryRoot, file, lineNumber, 1, project);

    private static void EmitAnalyzerSeverityFinding(
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        CheckState state, CompiledProject project, string file, int lineNumber,
        string trimmedLine)
    {
        EmitFinding(groups, state, project, file, lineNumber, SeverityRuleId,
            $"{trimmedLine} lowers every rule it covers");
    }

    private static void EmitUnscannedConfigFinding(
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        CheckState state, CompiledProject project, string file,
        string rawSpelling, UntrustedSpelling reason)
    {
        EmitFinding(groups, state, project, file, 1, SeverityRuleId,
            $"{rawSpelling} is not scanned: {PathHelper.DescribeUntrustedSpelling(reason)}");
    }

    private static void EmitTierInputFinding(
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        CheckState state, CompiledProject project, string file, int lineNumber,
        string key, string trimmedLine)
    {
        string propertyName = key[DotnetBuildPropertyPrefix.Length..];
        EmitFinding(groups, state, project, file, lineNumber, BuildPropRuleId,
            $"{trimmedLine} sets what the analyzers read for {propertyName}; only the project's generated editorconfig may carry it");
    }

    private static void EmitGeneratedCodeFinding(
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        CheckState state, CompiledProject project, string file, int lineNumber,
        string value, string trimmedLine)
    {
        string message = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            ? $"{trimmedLine} hides files from the analyzers"
            : $"{trimmedLine} overrides the package's generated_code; only the package sets it (R-038)";
        EmitFinding(groups, state, project, file, lineNumber, GeneratedRuleId, message);
    }

    // Roslyn picks between two global configs by their `global_level`: a rule-
    // specific `dotnet_diagnostic.<id>.severity` in any global config beats the
    // bulk `dotnet_analyzer_diagnostic.severity`, but the policy at a higher
    // level beats the consumer's for the same key in the section-less part. A
    // lowering line in the section-less part is therefore inert when the
    // consumer's file is a global config with explicit level L and the trusted
    // policy (also a global config) is at a higher level P that sets the same
    // key to a non-weakening value; the policy wins, the line has no effect,
    // and no SY-SEVERITY finding is reported here. Section entries do not get
    // the exemption: Roslyn applies a global config's section entries on top
    // of its section-less ones whatever the consumers' `global_level`, so a
    // section line always lowers the rule and must be reported.
    //
    // Per maintainer 2026-10-17 (plan-step2 Decisions): only the inject
    // file's generated lines are exempt, and only when the file IS the inject
    // file (path + hash match). Any other weakening line in that file - a
    // different value, a section entry, an id outside ArchOwnedIds - is still
    // reported. The policy-overrides-consumer exemption and the inject-line
    // exemption are conjoined: a line must BOTH be inert under the policy
    // override AND match an inject generated line to be dropped.
    private static void EmitGatedSeverityFinding(
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups,
        CheckState state, CompiledProject project, string file, int lineNumber,
        string key, string value, string trimmedLine,
        GlobalHeader fileHeader, Dictionary<string, PolicyEntry>? policyEntries,
        bool inSection, string gatedId,
        bool isInjectGlobalConfig, IReadOnlyList<string>? archOwnedIds)
    {
        if (!ShouldReportGatedSeverityWeakening(value, fileHeader, policyEntries, key, inSection))
        {
            return;
        }

        if (IsExemptInjectSeverityLine(isInjectGlobalConfig, key, value, inSection, archOwnedIds))
        {
            return;
        }

        string message = $"{trimmedLine} lowers gated rule {gatedId}";
        EmitFinding(groups, state, project, file, lineNumber, SeverityRuleId, message);
    }

    // The gated-severity exemption decision: true when the SY-SEVERITY finding must
    // be reported. Section entries are always reported (Roslyn applies them on top
    // of the section-less part regardless of `global_level`); a section-less line
    // is exempt only when the policy overrides it.
    private static bool ShouldReportGatedSeverityWeakening(string value, GlobalHeader fileHeader,
        Dictionary<string, PolicyEntry>? policyEntries, string key, bool inSection)
    {
        return IsSeverityWeakening(value)
            && (inSection || !IsOverriddenByPolicy(fileHeader, policyEntries, key));
    }

    // The gated-severity exemption predicate for the section-less part: the policy
    // overrides a consumer's lowering line when the consumer's file is a global
    // config with an explicit level L, the policy's level P is strictly higher than
    // L, and the policy sets the same key (case-insensitively, Roslyn's comparer) to
    // a non-weakening value. The case in point is the SDK's
    // `analysislevel_10_all.globalconfig` at level -100 setting `CA1516 = none` and
    // the policy at level 100 setting `CA1516 = error`. Section entries never use
    // this predicate: Roslyn applies a global config's section entries on top of its
    // section-less ones regardless of `global_level`, so the exemption is requested
    // only for section-less lines in EvaluateProperty.
    private static bool IsOverriddenByPolicy(GlobalHeader fileHeader,
        Dictionary<string, PolicyEntry>? policyEntries, string key)
    {
        return policyEntries is not null
            && fileHeader.IsGlobal
            && fileHeader.HasExplicitLevel
            && policyEntries.TryGetValue(key, out PolicyEntry entry)
            && entry.Level > fileHeader.Level
            && !IsSeverityWeakening(entry.Value);
    }

    private static bool IsTierInputKey(string key)
    {
        foreach (string tierKey in _tierInputKeys)
        {
            if (string.Equals(key, tierKey, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // Per M4 review 3 finding 6: the previous `project.IsBuildOutput` skip is gone.
    // Config files the build generates (obj/x.globalconfig with `is_global=true`,
    // lowered severities, ...) are scanned like any other. The SDK's generated
    // .editorconfig only contains `build_property.*` keys and, when the build
    // declares CompilerVisibleItemMetadata items, `[<full path>]` sections with
    // `build_metadata.*` keys, so it never matches the severity checks; its
    // `build_property.*` tier keys are exempt in EvaluateProperty
    // because the file is the one the manifest recorded as the SDK-generated
    // editorconfig, and RepositoryChecks verifies its content.
    //
    // Per maintainer 2026-10-17 (plan-step2 Decisions): the profile-mode
    // sy11a.inject.globalconfig is NOT exempt wholesale any more. The fix-6
    // whole-file skip is replaced by a per-line predicate at the SY-SEVERITY
    // emission site: only a section-less
    // `dotnet_diagnostic.<ID>.severity = none` for an <ID> in
    // ProfileRuleOwnership.ArchOwnedIds is dropped, and only when the file IS
    // the inject file (resolve-equal path + matching SHA-256). Any other
    // weakening line in the file - a different value, a section entry, an id
    // outside ArchOwnedIds, a SY-NOWARN-style grouping key like
    // `dotnet_analyzer_diagnostic.severity` - is still reported.
    private static bool IsExemptConfigFile(CheckState state, CompiledProject project, string file)
    {
        return PackageLocation.IsPackageFile(state.Trust, state.RepositoryRoot, state.SelfPolicy,
            project, file, state.Inject, state.ConfigFiles);
    }

    // True when `file` is the profile-mode inject globalconfig written by
    // InjectFileWriter for this run, path AND hash match. ResolveFinal on both
    // sides so a symlinked tempRoot lands on the same path; SHA-256 (hex,
    // lowercase) of the file's bytes must equal inject.InjectGlobalConfigHash
    // (the writer's hash over the exact text it wrote). Per #591 those bytes come
    // from the scan-time snapshot when there is one - the same bytes the trust
    // check hashed and the report parses - so a file swapped and restored after
    // the compiler read it no longer passes; a path the snapshot does not hold
    // returns false. Without a snapshot the hash is read from disk as before. A
    // file with the same name elsewhere, an altered copy at the inject path, or
    // an unreadable file all return false and the file is scanned normally.
    private static bool IsInjectGlobalConfigFile(CheckState state, CompiledProject project, string file)
    {
        if (state.Inject is null
            || string.IsNullOrEmpty(state.Inject.InjectGlobalConfigPath)
            || string.IsNullOrEmpty(state.Inject.InjectGlobalConfigHash))
        {
            return false;
        }

        if (PathHelper.HasUntrustedSpelling(file))
        {
            return false;
        }

        // #867: refuse a config whose `.`/`..` spelling the intake kept raw (a
        // link or an unresolvable prefix came before the segment). Scan reports
        // such a config before it gets here; this is a second guard in case a new
        // caller appears.
        if (project.RawConfigSpellings.TryGetValue(file, out string? rawSpelling)
            && PathHelper.HasUntrustedSpelling(rawSpelling))
        {
            return false;
        }

        if (PathHelper.ResolveFinal(file) is not { Length: > 0 } resolvedFile
            || PathHelper.ResolveFinal(state.Inject.InjectGlobalConfigPath) is not { Length: > 0 } resolvedPath
            || !string.Equals(resolvedFile, resolvedPath, TrustRoots.PathComparison))
        {
            return false;
        }

        string? hash = SnapshotOrDiskHash(state, file);
        if (string.IsNullOrEmpty(hash))
        {
            return false;
        }

        return string.Equals(hash, state.Inject.InjectGlobalConfigHash, StringComparison.OrdinalIgnoreCase);
    }

    // #591: the snapshot's hash of the bytes the scan-time trust check read when the scan
    // filled one (false, and no hash, for a file it never read), else the SHA-256
    // of the file as it is on disk now.
    private static string? SnapshotOrDiskHash(CheckState state, string file)
    {
        if (state.ConfigFiles is not { } snapshot)
        {
            return FileSha256.ComputeOrNull(file);
        }

        return snapshot.TryGetHash(file, out string? hash) ? hash : null;
    }

    // Issue #478: in dotnet mode the compiler must also have read the recorded bytes (InjectCompileTimeHash).
    // IsInjectGlobalConfigFile returns false when state.Inject is null, so the `!` below is safe.
    private static bool IsTrustedInjectGlobalConfig(CheckState state, CompiledProject project, string file)
    {
        return IsInjectGlobalConfigFile(state, project, file)
            && InjectCompileTimeHash.Matches(project, file, state.Inject!.InjectGlobalConfigHash, state.Inject);
    }

    // The line predicate (maintainer 2026-10-17, plan-step2 Decisions,
    // item 5): true when a SY-SEVERITY finding must be dropped because this
    // exact line is one of the `dotnet_diagnostic.<ID>.severity = none` lines
    // the inject writer wrote for an arch-owned id, in the section-less part
    // of the inject file. All four conditions must hold:
    //   - the file is the inject globalconfig (path + hash);
    //   - the line is section-less (a section line is a real lower
    //     override Roslyn applies on top of section-less rules);
    //   - the key parses as `dotnet_diagnostic.<ID>.severity` and <ID> is in
    //     `archOwnedIds` (case-insensitive after the standard
    //     `ToUpperInvariant`); in production this list is
    //     ProfileRuleOwnership.ArchOwnedIds, carried on InjectPolicy.
    //   - the value is exactly `none` (case-insensitive, trimmed).
    // Tests (0006 step 2, plan-step2 decisions) call this through
    // InternalsVisibleTo; it is pure so the test suite can cover each
    // condition in isolation. `archOwnedIds` may be null or empty (outside
    // profile mode): then no id matches, so the predicate returns false and
    // the line stays reported.
    internal static bool IsExemptInjectSeverityLine(
        bool isInjectGlobalConfig,
        string key,
        string value,
        bool inSection,
        IReadOnlyList<string>? archOwnedIds)
    {
        if (!isInjectGlobalConfig || inSection)
        {
            return false;
        }

        if (!string.Equals(value.Trim(), "none", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!TryExtractGatedDiagnosticId(key, out string gatedId))
        {
            return false;
        }

        if (archOwnedIds is null || archOwnedIds.Count is 0)
        {
            return false;
        }

        foreach (string ownedId in archOwnedIds)
        {
            if (string.Equals(ownedId, gatedId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The project's own SDK-generated editorconfig: the exact path the manifest
    // recorded from $(GeneratedMSBuildEditorConfigFile) (sy11a-lint.targets), so a
    // file at another folder, with another project's name or different casing is
    // not exempt. RepositoryChecks verifies the file itself (existence, readability
    // and content), so this scanner does not open it.
    private static bool IsOwnGeneratedEditorConfig(CompiledProject project, string file)
    {
        string? recorded = PackageLocation.GetProperty(project, PackageLocation.Properties.GeneratedEditorConfigFile);
        return !string.IsNullOrEmpty(recorded) && PathHelper.PathsEqual(recorded, file);
    }

    // The project's own package-generated-code editorconfig (R-038, #121): the exact
    // path the manifest recorded from $(Sy11aGeneratedCodeConfigFile), compared with
    // PathHelper.PathsEqual so a file at another folder, with another project's name
    // or different casing is not exempt. RepositoryChecks verifies the file itself
    // (presence among the config files, readability and content), so this scanner
    // does not open it.
    private static bool IsOwnGeneratedCodeConfig(CompiledProject project, string file)
    {
        string? recorded = PackageLocation.GetGeneratedCodeConfigFile(project);
        return !string.IsNullOrEmpty(recorded) && PathHelper.PathsEqual(recorded, file);
    }

    // The effective values of `keys` in the global section of an editorconfig, read
    // the way Microsoft.CodeAnalysis does: the section-less part reaches the
    // analyzers when the file is global. Roslyn itself treats a file as global when
    // the `is_global` key is present in the section-less part at all, whatever its
    // value, or when the file is named exactly `.globalconfig` (verified against the
    // SDK 10.0.106 compiler on this machine: an editorconfig with `is_global = false`
    // still feeds global options to the analyzers, a `.globalconfig` next to the
    // project does too without any `is_global` line, while a `<name>.globalconfig`
    // without `is_global` does not). The lint is deliberately stricter and only
    // accepts an explicit `is_global = true`, so it fails closed on files the
    // compiler would still read. The key and the value are case-insensitive, the
    // value is trimmed and the last assignment in the global section wins; an
    // `is_global` line inside a section does not count.
    //
    // Returns whether the file is global (the lint's rule) and the 1-based line
    // numbers of every line the SDK's GenerateMSBuildEditorConfigFileCore never
    // writes. In the global section that is anything but blank lines, comments, the
    // `is_global` line and `build_property.<name>` lines. When the build declares
    // CompilerVisibleItemMetadata items, the task also writes one `[<full path>]`
    // section per item of the requested item type (the header names
    // the item's full path, as Path.GetFullPath spells it) carrying one
    // `build_metadata.<ItemType>.<MetadataName>` line per requested metadata name;
    // those sections are part of the SDK's output shape and accepted. Everything
    // else stays foreign (round-6 review of 0002 M1, should-fix 1): a relative or
    // glob section header such as `[*.cs]`, any other key inside any section
    // (`build_property.*`, `is_global`, ...), a `build_metadata` key in the global
    // section, and a line the grammar cannot parse. `values` is filled only when the
    // file is global; a wanted key that never appears outside a section is absent
    // from `values`, and the caller treats that as a mismatch of its own.
    internal static (bool IsGlobal, List<int> ForeignLines) CollectGlobalValues(string[] lines,
        IReadOnlyList<string> keys, Dictionary<string, string> values)
    {
        string? sectionName = null;
        bool inPathSection = false;
        bool? isGlobal = null;
        List<int> foreign = [];
        Dictionary<string, string> globals = [with(StringComparer.OrdinalIgnoreCase)];
        for (int i = 0; i < lines.Length; i++)
        {
            string rawLine = lines[i];
            int first = IndexOfFirstNonBlank(rawLine);
            if (first < 0 || rawLine[first] is '#' or ';')
            {
                continue;
            }

            string trimmed = rawLine[first..].TrimEnd();
            Match header = SectionHeaderRegex.Match(trimmed);
            if (header.Success)
            {
                sectionName = header.Groups["name"].Value;
                inPathSection = IsAbsolutePath(sectionName);
                if (!inPathSection)
                {
                    foreign.Add(i + 1);
                }

                continue;
            }

            Match property = PropertyRegex.Match(trimmed);
            if (!property.Success)
            {
                foreign.Add(i + 1);
                continue;
            }

            string key = property.Groups["key"].Value;
            string value = property.Groups["value"].Value.Trim();
            if (sectionName is null)
            {
                EvaluateGlobalKey(key, value, globals, foreign, i + 1, ref isGlobal);
            }
            else if (!inPathSection || !IsItemMetadataKey(key))
            {
                foreign.Add(i + 1);
            }
        }

        if (isGlobal is true)
        {
            MergeGlobalValues(globals, keys, values);
        }

        return (isGlobal is true, foreign);
    }

    // The section-less part: the `is_global` line (the last assignment wins), the
    // `build_property.*` values, and everything else is a foreign line.
    private static void EvaluateGlobalKey(string key, string value, Dictionary<string, string> globals,
        List<int> foreign, int lineNumber, ref bool? isGlobal)
    {
        if (string.Equals(key, IsGlobalKey, StringComparison.OrdinalIgnoreCase))
        {
            isGlobal = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }
        else if (key.StartsWith(DotnetBuildPropertyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            globals[key] = value;
        }
        else
        {
            foreign.Add(lineNumber);
        }
    }

    // True for a section header the SDK's GenerateMSBuildEditorConfig task writes for
    // CompilerVisibleItemMetadata items: `[<full path>]`, the full path of the item
    // itself. Any other header - a glob such as `[*.cs]`, a relative name, a bare
    // word - is a line the generated editorconfig never carries.
    private static bool IsAbsolutePath(string name)
        => Path.IsPathFullyQualified(name);

    // `build_metadata.<ItemType>.<MetadataName>`: the only key shape
    // GenerateMSBuildEditorConfig writes inside a `[<full path>]` section, one line
    // per requested metadata name of the item. The item type and the metadata name
    // are non-empty; anything else inside a section is foreign.
    private static bool IsItemMetadataKey(string key)
    {
        if (!key.StartsWith(DotnetBuildMetadataPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string rest = key[DotnetBuildMetadataPrefix.Length..];
        int separator = rest.IndexOf('.', StringComparison.Ordinal);
        return separator > 0 && separator < rest.Length - 1;
    }

    private static void MergeGlobalValues(Dictionary<string, string> globals, IReadOnlyList<string> keys,
        Dictionary<string, string> values)
    {
        foreach ((string key, string value) in globals)
        {
            foreach (string wanted in keys)
            {
                if (string.Equals(key, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    values[wanted] = value;
                }
            }
        }
    }

    private static bool TryExtractGatedDiagnosticId(string key, out string id)
    {
        id = string.Empty;
        if (!key.StartsWith(DotnetDiagnosticPrefix, StringComparison.OrdinalIgnoreCase)
            || !key.EndsWith(SeveritySuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int idStart = DotnetDiagnosticPrefix.Length;
        int idLength = key.Length - idStart - SeveritySuffix.Length;
        if (idLength <= 0)
        {
            return false;
        }

        string rawId = key.Substring(idStart, idLength);
        if (!IsLikelyAnalyzerId(rawId))
        {
            return false;
        }

        id = rawId.ToUpperInvariant();
        return true;
    }

    private static bool IsAnalyzerSeverityKey(string key)
    {
        if (!key.StartsWith(DotnetAnalyzerPrefix, StringComparison.OrdinalIgnoreCase)
            || !key.EndsWith(SeveritySuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string middle = key.Substring(DotnetAnalyzerPrefix.Length, key.Length - DotnetAnalyzerPrefix.Length - SeveritySuffix.Length);
        return middle.Length is 0
            || (middle.StartsWith("." + CategoryPrefix, StringComparison.OrdinalIgnoreCase)
                && middle.Length > (1 + CategoryPrefix.Length));
    }

    private static bool IsSeverityWeakening(string value)
    {
        string lowered = value.Trim().ToLowerInvariant();
        return lowered is not ("warning" or "error");
    }

    private static bool IsLikelyAnalyzerId(string candidate)
    {
        if (candidate.Length is 0)
        {
            return false;
        }
        foreach (char c in candidate)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_'))
            {
                return false;
            }
        }
        return true;
    }

    // The index of the first non-whitespace character, -1 when the line is all
    // whitespace. Shared with the inject writer's line reader (same assembly):
    // both parse gate-owned line formats with the same blank rule.
    internal static int IndexOfFirstNonBlank(string line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            if (!char.IsWhiteSpace(line[i]))
            {
                return i;
            }
        }

        return -1;
    }
}
