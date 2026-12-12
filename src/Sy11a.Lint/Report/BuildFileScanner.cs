using System.Diagnostics.CodeAnalysis;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

internal static class BuildFileScanner
{
    private const string NoWarnRuleId = "SY-NOWARN";
    private const string BuildPropRuleId = "SY-BUILDPROP";
    private const string NoWarnElement = "NoWarn";
    private const string WarningsNotAsErrorsElement = "WarningsNotAsErrors";
    private const string AllValue = "All";
    private const string FalseValue = "false";
    private const string TrueValue = "true";
    private const string RootDirectoryBuildProps = "Directory.Build.props";

    // Mirrors src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props. Compared case-insensitively.
    internal static readonly IReadOnlyDictionary<string, string> PackageProperties =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["AnalysisLevel"] = "11.0-all",
            ["EnforceCodeStyleInBuild"] = "true",
            ["TreatWarningsAsErrors"] = "true",
            ["GenerateDocumentationFile"] = "true",
        };

    // Properties a build-file line must not set. SY-BUILDPROP reports every line that
    // sets one, because the recorded value alone is consumer-controlled: Directory.Build.
    // targets can set any of these after the SDK and package props are imported, so a run
    // that trusts the value would let a build-file line rewrite the audit. With --self-
    // policy, a subset of these ("the package's own properties") is exempt for lines in
    // exactly four files; every other property / file is never exempt. TrustRoots and the
    // SY-SDK band are decided independently.
    //
    // STOP-GAP for M4 review 3 findings 2 and 9: this list is incomplete. Imports from
    // outside the repository and code run during the build (Exec, UsingTask, source
    // generators) can still get around it. The MSBuild-logger redesign is the follow-up.
    // The names below are MSBuild properties and PackageReference ids that bypass the
    // recorded compile environment in ways that a build-file line can do alone (the
    // logger captures the rest from inside the Csc invocation). Compared case-
    // insensitively per M4 fix 12 finding 2 (MSBuild property names are case-
    // insensitive).
    internal static readonly IReadOnlySet<string> DisallowedRepoBuildProperties =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Sy11aAnalyzersVersion",
            "Sy11aAuditedSdkVersion",
            "Sy11aAnalyzersPackageDir",
            // Case 0006 step 2, point 7: the profile-mode inject's gate
            // tokens. A repository that pre-sets Sy11aInjectFile steers the
            // generated-file path the lint writes; the lint controls it from
            // -p: at BuildRunner.BuildArguments, so the value is not user-
            // controlled and a build-file line that names it is a SY-BUILDPROP
            // (mirroring Sy11aLintRunDir's handling today).
            "Sy11aInjectFile",
            // #516: the one property that names the profile overlay; the lint passes it from -p: only when a
            // profile is named.
            "Sy11aInjectProfileGlobalConfig",
            "NuGetPackageRoot",
            "NETCoreSdkVersion",
            "NetCoreRoot",
            "RestorePackagesPath",
            // 0006 R-052: only the profile inject sets it.
            "Sy11aProfileMode",
            // Stop-gap list, M4 review 3 finding 2.
            "AfterMicrosoftNETSdkTargets",
            "BeforeMicrosoftNETSdkTargets",
            "CustomBeforeMicrosoftCommonTargets",
            "CustomAfterMicrosoftCommonTargets",
            "CustomBeforeDirectoryBuildTargets",
            "CustomAfterDirectoryBuildTargets",
            "CustomBeforeMicrosoftCommonProps",
            "CustomAfterMicrosoftCommonProps",
            // Per M4 review 5 finding 2: the lint passes this on every inner build
            // to inject the targets into a multi-target project's outer cross-
            // targeting build (which loads Microsoft.Common.CrossTargeting.targets
            // instead of Microsoft.Common.targets and therefore does not import
            // CustomAfterDirectoryBuildTargets). Setting it from a build file would
            // re-route the targets file path; the lint sets it itself from the
            // -p: switch and the value is not user-controlled.
            "CustomAfterMicrosoftCommonCrossTargetingTargets",
            // Stop-gap list, M4 review 3 finding 9.
            "TreatAsLocalProperty",
            "ErrorLog",
            "Sy11aLintRunDir",
            "CscToolPath",
            "CscToolExe",
            "CSharpCoreTargetsPath",
            "RoslynTargetsPath",
            "CodeAnalysisRuleSet",
        };

    // The PackageReference / PackageVersion id that replaces the SDK's compiler with a
    // separate toolset. A consumer with one of these can swap the compiler the build uses
    // for an arbitrary Roslyn; the only way to detect this in the file scanner is to
    // refuse the reference at the line. The logger redesign will replace this with a
    // verified compiler path under NetCoreRoot/sdk/<v>/Roslyn. The scanner now uses a
    // set of ids (see BuildFileXmlScanner._disallowedCompilerPackageIds); the const is
    // kept here for downstream consumers/tests that import it as a single id.
    internal const string DisallowedCompilerPackageId = "Microsoft.Net.Compilers.Toolset";

    // The subset of DisallowedRepoBuildProperties that the package itself sets (in
    // Sy11a.Analyzers.csproj and the generated Sy11a.Analyzers.Generated.props). These
    // are the only properties for which a build-file line in the four exempt files is
    // skipped under --self-policy. Compared case-insensitively per M4 fix 12 finding 2.
    internal static readonly IReadOnlySet<string> PackageSelfProperties =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Sy11aAnalyzersVersion",
            "Sy11aAuditedSdkVersion",
            "Sy11aAnalyzersPackageDir",
        };

    // The subset of DisallowedRepoBuildProperties that the lint's targets or MSBuild
    // built-ins record (NuGetPackageRoot, NetCoreRoot, NETCoreSdkVersion,
    // RestorePackagesPath). No repository build file should set these; if one does, the
    // line is reported at that line. The fallback at the project file is suppressed for
    // every name in DisallowedRepoBuildProperties (see MaybeEmitFallbackAtProjectFile).
    // Compared case-insensitively per M4 fix 12 finding 2.
    internal static readonly IReadOnlySet<string> LintRecordedTrustProperties =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NuGetPackageRoot",
            "NETCoreSdkVersion",
            "NetCoreRoot",
            "RestorePackagesPath",
        };

    // Properties that bypass the recorded compile environment only when a build file
    // sets them to false: any other value is allowed. IsBypassProperty reports a
    // recorded false at the offending line (or the project file when no line is
    // found) and IsAllowedBuildPropValue refuses the false line itself.
    private static readonly IReadOnlySet<string> _falseBypassProperties =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CodeAnalysisTreatWarningsAsErrors",
            "RunAnalyzers",
            "RunAnalyzersDuringBuild",
        };

    // Properties that bypass the recorded compile environment with any value but empty
    // or true (untrimmed since #1246 ruling 3, compared case-insensitively): IsBypassProperty reports every
    // other value at the offending line (or the project file when no line is found)
    // and IsAllowedBuildPropValue refuses every other value's line itself. Per the
    // round-5 review of 0002 M1, finding 2: only the SDK default (empty) and an
    // explicit true keep GenerateMSBuildEditorConfigFileCore writing the editorconfig
    // the SYT analyzers read the tier inputs from, so False, 0, no and an unevaluable
    // $(...) are all a consumer's choice and are flagged like the other unevaluable
    // values the scanner judges (empty or the documented default passes, everything
    // else is reported). ScanGeneratedEditorConfig is the first layer on the recorded
    // value; this name is the second. Not in DisallowedRepoBuildProperties: the empty
    // default and an explicit true are harmless, only the deviating values lie about
    // the tier inputs. EnableNETAnalyzers belongs here too (#1246 review, minor 2):
    // the SDK defaults the empty value and adds NetAnalyzers only on an exact
    // `== 'true'`, so a padded true, no or 0 drops them like a false does.
    private static readonly IReadOnlySet<string> _emptyOrTrueBypassProperties =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "EnableNETAnalyzers",
            "GenerateMSBuildEditorConfigFile",
        };

    public static void ScanNoWarn(string repositoryRoot, CompiledProject project,
        RuleCatalog catalog, BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        ScanNoWarnEntries(repositoryRoot, project, project.NoWarn, catalog, cache, groups, NoWarnElement,
            suffix: "NoWarn");
        ScanNoWarnEntries(repositoryRoot, project, project.WarningsNotAsErrors, catalog, cache, groups,
            WarningsNotAsErrorsElement, suffix: "WarningsNotAsErrors");
    }

    private static void ScanNoWarnEntries(string repositoryRoot, CompiledProject project,
        IReadOnlyList<string> entries, RuleCatalog catalog, BypassFileCache cache,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups, string elementName, string suffix)
    {
        HashSet<string> gated = CollectGatedIds(entries, catalog);
        if (gated.Count is 0)
        {
            return;
        }

        NoWarnScan scan = new(repositoryRoot, project, cache, groups, elementName, suffix);
        HashSet<string> definite = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string file in cache.GetBuildFiles())
        {
            NoWarnFileState state = CollectNoWarnFileState(cache, file, elementName, gated);
            EmitNoWarnFileState(scan, state, gated, definite);
        }

        foreach (string id in gated)
        {
            if (definite.Contains(id))
            {
                continue;
            }

            string message = $"{id} is listed in {suffix}";
            BypassScanner.AddProjectFileFallback(repositoryRoot, project, NoWarnRuleId, message, cache, groups);
        }
    }

    private static NoWarnFileState CollectNoWarnFileState(BypassFileCache cache, string file, string elementName,
        HashSet<string> gated)
    {
        BuildFileIndex index = cache.GetBuildFileIndex(file);
        NoWarnFileState state = new(file);
        CollectNoWarnElements(cache, file, elementName, gated, index, state);
        CollectNoWarnHits(cache, file, elementName, gated, index, state);
        return state;
    }

    private static void CollectNoWarnElements(BypassFileCache cache, string file, string elementName,
        HashSet<string> gated, BuildFileIndex index, NoWarnFileState state)
    {
        IReadOnlyList<(int Line, int Column)> opens = index.ElementOpens.GetValueOrDefault(elementName) ?? [];
        IReadOnlyList<(int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn)> spans =
            index.ElementSpans.GetValueOrDefault(elementName) ?? [];
        for (int i = 0; i < opens.Count; i++)
        {
            (int line, int column) = opens[i];
            (int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn) span =
                i < spans.Count ? spans[i] : (line, column, null, null);
            NoWarnElementState element = new(file, line, column, span);
            string? value = ExtractElementText(cache, file, line - 1, column, elementName);
            if (value is null)
            {
                state.Unknown.Add(element);
                continue;
            }

            foreach (string entry in value.Split([';', ','], StringSplitOptions.TrimEntries))
            {
                if (gated.Contains(entry))
                {
                    _ = element.Listed.Add(entry.ToUpperInvariant());
                }
            }

            state.Known.Add(element);
        }
    }

    private static void CollectNoWarnHits(BypassFileCache cache, string file, string elementName,
        HashSet<string> gated, BuildFileIndex index, NoWarnFileState state)
    {
        IReadOnlyList<int>? lines = index.InsideLines.GetValueOrDefault(elementName);
        if (lines is null)
        {
            return;
        }

        foreach (int lineNumber in lines)
        {
            string? line = WithoutComments(cache.GetBuildFileLine(file, lineNumber - 1), index, lineNumber);
            if (line is null)
            {
                continue;
            }

            foreach (string id in gated)
            {
                int column = FindIdColumn(line, id);
                if (column >= 0)
                {
                    AddNoWarnHit(state.Hits, id, lineNumber, column);
                }
            }
        }
    }

    private static void AddNoWarnHit(Dictionary<string, List<(int Line, int Column)>> hits, string id, int line,
        int column)
    {
        if (!hits.TryGetValue(id, out List<(int Line, int Column)>? locations))
        {
            locations = [];
            hits[id] = locations;
        }

        locations.Add((line, column));
    }

    private static void EmitNoWarnFileState(NoWarnScan scan, NoWarnFileState state, HashSet<string> gated,
        HashSet<string> definite)
    {
        foreach ((string id, List<(int Line, int Column)> locations) in state.Hits)
        {
            _ = definite.Add(id);
            foreach ((int line, int column) in locations)
            {
                AddNoWarnFinding(scan, (state.File, line, column), id);
            }
        }

        foreach (NoWarnElementState element in state.Known)
        {
            foreach (string id in element.Listed)
            {
                _ = definite.Add(id);
                AddNoWarnElementFinding(scan, element, id, state.Hits);
            }
        }

        foreach (NoWarnElementState element in state.Unknown)
        {
            foreach (string id in gated)
            {
                AddNoWarnElementFinding(scan, element, id, state.Hits);
            }
        }
    }

    private static void AddNoWarnElementFinding(NoWarnScan scan, NoWarnElementState element, string id,
        Dictionary<string, List<(int Line, int Column)>> hits)
    {
        (int findingLine, int findingColumn) = FindHitInside(element.Span, hits.GetValueOrDefault(id))
            ?? (element.Line, element.Column);
        AddNoWarnFinding(scan, (element.File, findingLine, findingColumn), id);
    }

    // The line as the line search reads it (#1246): every comment on it is
    // blanked, column for column, so an id that only a comment names is not
    // listed, and an id after a comment keeps its column.
    private static string? WithoutComments(string? line, BuildFileIndex index, int lineNumber)
    {
        if (line is null || !index.CommentSpans.TryGetValue(lineNumber, out IReadOnlyList<(int Start, int End)>? spans))
        {
            return line;
        }

        char[] chars = line.ToCharArray();
        foreach ((int start, int end) in spans)
        {
            Array.Fill(chars, ' ', start, Math.Min(end, chars.Length) - start);
        }

        return new string(chars);
    }

    private static (int Line, int Column)? FindHitInside(
        (int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn) span,
        IReadOnlyList<(int Line, int Column)>? hits)
    {
        if (hits is null)
        {
            return null;
        }

        foreach ((int line, int column) in hits)
        {
            if (line < span.OpenLine)
            {
                continue;
            }

            if (span.CloseLine is not { } closeLine)
            {
                return (line, column);
            }

            if (line > closeLine
                || (line == span.OpenLine && column < span.OpenColumn)
                || (line == closeLine && span.CloseColumn is { } closeColumn && column >= closeColumn))
            {
                continue;
            }

            return (line, column);
        }

        return null;
    }

    private static void AddNoWarnFinding(NoWarnScan scan, (string File, int Line, int Column) at, string id)
    {
        string message = $"{id} is listed in {scan.Suffix}";
        BypassScanner.AddFinding(scan.Groups, NoWarnRuleId, message, scan.RepositoryRoot, at.File, at.Line, at.Column,
            scan.Project);
    }

    public static void ScanBuildProp(CheckState state, CompiledProject project,
        BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (!IsPackagePresent(state, project))
        {
            return;
        }

        if (!PackageLocation.IsPackageApplied(state.Trust, state.RepositoryRoot, state.SelfPolicy, project, state.Inject,
            state.ConfigFiles))
        {
            string message = "the package's Sy11a.Analyzers.globalconfig is not applied"
                + PackageDirConfigNote(project);
            BypassScanner.AddFinding(groups, BuildPropRuleId, message, state.RepositoryRoot,
                project.ProjectPath ?? project.ProjectName, 1, 1, project);
        }

        string? expectedAnalysisLevel = TryGetProperty(project, "AnalysisLevel");

        foreach (KeyValuePair<string, string> entry in project.Properties)
        {
            if (IsBypassProperty(entry.Key, entry.Value, expectedAnalysisLevel, out string? message))
            {
                EmitBuildPropertyFinding(state, project, entry.Key, message, expectedAnalysisLevel,
                    cache, groups);
            }
        }
    }

    // #841, #867: both "the policy is not applied" findings (this one and RepositoryChecks
    // .ScanNoPolicy) name the rejected raw spelling: the recorded
    // Sy11aAnalyzersPackageDir when it has one, otherwise the package's main config
    // file (only that one - any other config file with a bad spelling is not what
    // the finding refuses), with the reason UntrustedSpellingNote spells out.
    // The package dir is set by every consumer build, but its spelling is clean
    // there (no note); the config spelling must still be checked, so fall
    // through instead of returning an empty note.
    internal static string PackageDirConfigNote(CompiledProject project)
    {
        string? packageDir = TryGetProperty(project, "Sy11aAnalyzersPackageDir");
        if (!string.IsNullOrEmpty(packageDir)
            && UntrustedSpellingNote.For([packageDir], fileName: null) is { Length: > 0 } dirNote)
        {
            return dirNote;
        }

        // #867: ConfigFiles holds the collapsed path; map through the raw-spelling
        // side table so a kept `..` config spelling still names its reason.
        return UntrustedSpellingNote.For(
            project.ConfigFiles.Select(f => project.RawConfigSpellings.GetValueOrDefault(f, f)),
            "Sy11a.Analyzers.globalconfig");
    }

    internal static bool IsPackagePresent(CheckState state, CompiledProject project)
    {
        // Present = Sy11aAnalyzersVersion non-empty OR a PackageReference named Sy11a.Analyzers.
        // Lookalikes (own analyzers, own globalconfig at the right name) no longer count; the
        // trusted-location check is in PackageLocation.IsPackageApplied.
        _ = state;
        return PackageLocation.HasPackageReference(project)
            || PackageLocation.HasRecordedPackageVersion(project);
    }

    // Per M4 review 3 stop-gap for findings 2 and 9, plus items 5 and 11: walk every
    // build file (csproj/props/targets/nuget.config/Directory.Build.rsp) and emit a
    // SY-BUILDPROP for each disallowance at the offending line. The list of patterns is
    // NOT complete - imports from outside the repository and code run during the build
    // (Exec, UsingTask, source generators) can still get around it. The MSBuild-logger
    // redesign is the follow-up. Idempotent: re-running the gate finds the same lines.
    //
    // Per M4 fix 10 finding 4: Include/Update/Sdk/globalPackagesFolder/TreatAsLocalProperty
    // are parsed with XDocument (see BuildFileXmlScanner); the line-based helpers below
    // cover only the tokens the XML parser does not, namely the rest of
    // DisallowedRepoBuildProperties and the Sy11aLint* / Sy11aInject* element-name
    // gate-token check.
    internal static void ScanRepoStopGapBuildProperties(CheckState state, CompiledProject project,
        BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        foreach (string file in cache.GetBuildFiles())
        {
            string name = Path.GetFileName(file);

            // Per M4 review 3 finding 5: a tracked Directory.Build.rsp (any casing,
            // anywhere in the repository) is applied automatically by the build and is
            // not scanned by the gate's element parser. With -noAutoResponse ignored by
            // us, the only signal is the file itself at line 1.
            if (string.Equals(name, "Directory.Build.rsp", StringComparison.OrdinalIgnoreCase))
            {
                BypassScanner.AddFinding(groups, BuildPropRuleId,
                    "response files are not applied by the gate; move the switches into build files",
                    state.RepositoryRoot, file, 1, 1, project);
                continue;
            }

            ScanRepoStopGapFile(state, project, file, cache, groups);
        }
    }

    private static void ScanRepoStopGapFile(CheckState state, CompiledProject project,
            string file, BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        // XML-based stop-gap scan (M4 fix 10 finding 4 + M4 review 4 finding 1):
        // Include/Update, Sdk, globalPackagesFolder, TreatAsLocalProperty, every
        // gate-token hit (Sy11aLint*, _Sy11aLint*, sy11a-lint, every name in
        // DisallowedRepoBuildProperties / ProjectPropertyNames.Expected). Every
        // build file is parsed with XDocument + SetLineInfo; an unparseable file
        // is SY-BUILDPROP at line 1. Per M4 review 4 finding 14: cached in
        // BypassFileCache so multi-project runs do not re-parse the same file for
        // every project.
        //
        // Exemptions (applied here, not in the scanner, so the scanner stays
        // shape-agnostic). Per M4 review 5 finding 3 + M4 review 6 finding 1,
        // three exemptions apply:
        //   - the four in-tree exempt files (IsExemptInTreeBuildFile) are
        //     exempt only for the package-set names (IsExemptedInTreeBuildFileHit);
        //   - the tracked lint targets file is exempt for the gate-token hits
        //     it actually uses (IsExemptedLintTargetHit), provided its content
        //     matches the running lint's copy byte-for-byte (via
        //     IsLintTargetsFileWithByteMatch);
        //   - the tracked lint csproj src/Sy11a.Lint/Sy11a.Lint.csproj is
        //     exempt for its narrower hit set (IsExemptedLintCsprojHit).
        bool lintTargetsExempt = IsLintTargetsFileWithByteMatch(state, file);
        bool inTreeExempt = state.SelfPolicy && IsExemptInTreeBuildFile(state, file);
        bool lintCsprojExempt = IsExemptedLintCsprojBuildFile(state, file);
        IReadOnlyList<BuildFileXmlScanner.XmlFinding> xmlFindings = cache.GetXmlFindings(file);
        foreach (BuildFileXmlScanner.XmlFinding xmlFinding in xmlFindings)
        {
            // Per M4 fix 19 item 3: the four in-tree exempt files are trusted only
            // for the package-set names (PackageSelfProperties). Every other
            // gate-property hit in those files (ErrorLog, RestorePackagesPath,
            // NuGetPackageRoot, an explicit SDK import, ...) is still reported
            // even under --self-policy; the exemption is per-finding, not per-
            // file.
            if (inTreeExempt && IsExemptedInTreeBuildFileHit(xmlFinding.Message))
            {
                continue;
            }

            if (lintTargetsExempt && IsExemptedLintTargetHit(xmlFinding.Message))
            {
                continue;
            }

            if (lintCsprojExempt && IsExemptedLintCsprojHit(xmlFinding.Message))
            {
                continue;
            }

            BypassScanner.AddFinding(groups, xmlFinding.RuleId, xmlFinding.Message,
                state.RepositoryRoot, file, xmlFinding.Line, xmlFinding.Column, project);
        }
    }

    // Per M4 fix 10 finding 3: the lint's tracked in-tree targets file is exempt only
    // for the stop-gap tokens it actually uses (Sy11aLint*, _Sy11aLint*, ErrorLog,
    // the literal "sy11a-lint") and only if its content equals the targets file the
    // running lint passes to the build (compare bytes; the lint's copy is next to its
    // dll at <AppContext.BaseDirectory>/sy11a-lint.targets). Every other token in the
    // file is scanned. Outside --self-policy the exemption is off. Per M4 review 4
    // finding 9: the file must also be tracked in the repository (a custom copy at
    // this path is not exempt); `IsExemptInTreeBuildFile` no longer short-circuits
    // for the file. The inject targets file (sy11a.inject.targets, T3 - 0006
    // step 2) follows the same rule: same hit filter applies (extended for the
    // inject tokens), same byte match against the running lint's own copy.
    private static bool IsLintTargetsFileWithByteMatch(CheckState state, string file)
    {
        if (!InTreeExemptionApplies(state))
        {
            return false;
        }

        string normalizedFile = PathHelper.NormalizeAbsolute(file);
        string normalizedRoot = PathHelper.NormalizeAbsolute(state.RepositoryRoot);
        string lintTargetsDir = Path.Combine(normalizedRoot, "src", "Sy11a.Lint");
        string lintTargets = PathHelper.NormalizeAbsolute(Path.Combine(lintTargetsDir, "sy11a-lint.targets"));
        string injectTargets = PathHelper.NormalizeAbsolute(Path.Combine(lintTargetsDir, "sy11a.inject.targets"));

        string? runtimePath = null;
        if (string.Equals(normalizedFile, lintTargets, TrustRoots.PathComparison))
        {
            runtimePath = Path.Combine(AppContext.BaseDirectory, "sy11a-lint.targets");
        }
        else if (string.Equals(normalizedFile, injectTargets, TrustRoots.PathComparison))
        {
            runtimePath = Path.Combine(AppContext.BaseDirectory, "sy11a.inject.targets");
        }

        if (runtimePath is null)
        {
            return false;
        }

        if (!state.Tracked.IsTracked(normalizedFile))
        {
            return false;
        }

        return FilesAreByteEqual(normalizedFile, runtimePath);
    }

    // The tokens the lint's tracked targets file legitimately uses, as
    // the prefixes a finding's message may carry: the gate-property
    // names the targets file writes literally, the lint's own token
    // names, and the package-property names.
    private static readonly string[] _exemptedLintTargetTokens =
    [
        "Sy11aLint",
        "_Sy11aLint",
        "Sy11aInject",
        "_Sy11aInject",
        "ErrorLog",
        "sy11a-lint",
        "sy11a.inject",
        "Sy11aAnalyzers",
        "Sy11aAudited",
        "NuGetPackage",
        "NetCore",
    ];

    // True when a finding's message names one of the tokens the lint's tracked
    // targets file legitimately uses. Used together with
    // IsLintTargetsFileWithByteMatch to apply the per-file exemption: the
    // scanner never sees a file's path equality, so the stop-gap exemption is
    // applied here. The same exemption covers the inject targets file
    // (sy11a.inject.targets), with the matching inject tokens added below.
    //
    // The lint targets file references several gate-property names literally: the
    // Sy11aAnalyzersVersion / Sy11aAuditedSdkVersion / Sy11aAnalyzersPackageDir
    // text in comment blocks, the ErrorLog property group (the consumer-configurable
    // MSBuild property a build file must not reassign), and Sy11aLintRunDir (the
    // gate condition itself). The scanner cannot distinguish a literal in a comment
    // or the gate's own property group from a real element assignment, so the
    // per-file exemption catches them. The filter is safe to be permissive here
    // because it only fires when the file is also byte-matched against the running
    // lint's own copy; a consumer copy of the targets file does not benefit.
    // Sy11aSdk* and NETCoreSdk* were dropped per M4 review 6 finding 1: Sy11aSdk
    // matches no gate name, and NETCoreSdk is already covered by the case-
    // insensitive NetCore prefix.
    private static bool IsExemptedLintTargetHit(string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return false;
        }

        return TextTokens.CarriesAny(
            message,
            _exemptedLintTargetTokens,
            static (text, token) => text.StartsWith(token, StringComparison.OrdinalIgnoreCase));
    }

    // True when a finding's message names one of the tokens the lint's
    // tracked csproj legitimately uses. Per M4 review 6 finding 1 the csproj
    // has a narrower hit set than the targets file: its only recognised
    // hits are the `sy11a-lint` literal (lines 9 and 65), the
    // `_Sy11aLintComputeContentHashes` target name (line 42) and the
    // `Sy11aAuditedSdkVersion` literal inside the embedded Lines attribute
    // (line 57), plus the `sy11a.inject` literal on the inject targets
    // Include line (148). The csproj never uses a `Sy11aInject*` property
    // name itself, so `Sy11aInject*` is not added here. Everything else
    // in the csproj is still scanned. Used together with
    // IsExemptedLintCsprojBuildFile.
    private static bool IsExemptedLintCsprojHit(string message)
    {
        return !string.IsNullOrEmpty(message)
            && TextTokens.CarriesAny(
                message,
                ["sy11a-lint", "sy11a.inject", "_Sy11aLint", "Sy11aAuditedSdkVersion"],
                static (text, token) => text.StartsWith(token, StringComparison.OrdinalIgnoreCase));
    }

    // Per M4 fix 19 item 3: a hit in one of the four in-tree exempt files (under
    // --self-policy) is exempt only when the finding refers to a package-set
    // property - the names Sy11aAnalyzersVersion, Sy11aAuditedSdkVersion,
    // Sy11aAnalyzersPackageDir that the package and Directory.Build.props set on
    // the consumer's behalf. Every other gate-token hit in those files
    // (ErrorLog, RestorePackagesPath, NuGetPackageRoot, a Sdk-style Import, a
    // compiler-toolset PackageReference, ...) is still reported. The check
    // parses the gate-property name out of the finding's message: every
    // BuildFileXmlScanner message starts with the property name and then ` is
    // ...` (`ErrorLog is a gate token; remove the element`, `ErrorLog is set or
    // used; ...`). Messages that do not follow that shape (the "cannot
    // evaluate" line, the "not well-formed" line, the globalPackagesFolder
    // line) skip the exemption and stay reported, which is the correct outcome
    // - a generic-shape SY-BUILDPROP at an exempt in-tree file is not the
    // package setting one of its own properties.
    private static bool IsExemptedInTreeBuildFileHit(string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return false;
        }

        int sepAt = message.IndexOf(" is ", StringComparison.Ordinal);
        if (sepAt <= 0)
        {
            return false;
        }

        string name = message[..sepAt];
        return PackageSelfProperties.Contains(name);
    }

    private static bool FilesAreByteEqual(string a, string b)
    {
        try
        {
            if (!File.Exists(a) || !File.Exists(b))
            {
                return false;
            }

            byte[] aBytes = File.ReadAllBytes(a);
            byte[] bBytes = File.ReadAllBytes(b);
            return aBytes.AsSpan().SequenceEqual(bBytes);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static bool IsBypassProperty(string name, string value, string? expectedAnalysisLevel,
        [NotNullWhen(true)] out string? message)
    {
        if (DisallowedRepoBuildProperties.Contains(name))
        {
            message = $"{name} is '{UntrustedSpellingNote.Neutralise(value)}'; the repository must not record it; remove the line, or move to where the package sets it";
            return true;
        }

        if (PackageProperties.TryGetValue(name, out string? expected))
        {
            if (string.Equals(value, expected, StringComparison.OrdinalIgnoreCase))
            {
                message = null;
                return false;
            }

            message = $"{name} is '{UntrustedSpellingNote.Neutralise(value)}'; the policy sets '{expected}'";
            return true;
        }

        // #1246 ruling 3: the recorded value is untrimmed, and the false match
        // PRODUCES the finding, so it is trimmed here: a padded false stays a
        // finding (the strict side; MSBuild's own compare would not disable
        // the analyzers with it).
        if (_falseBypassProperties.Contains(name))
        {
            return SetValueMessage(name, value,
                allowed: !string.Equals(value.Trim(), FalseValue, StringComparison.OrdinalIgnoreCase), out message);
        }

        // #1246 ruling 3: empty or true is the SAFE value, so it is matched
        // exactly, as the SDK's `== 'true'` and `== ''` conditions do: a
        // padded true writes no editorconfig.
        if (_emptyOrTrueBypassProperties.Contains(name))
        {
            return SetValueMessage(name, value,
                allowed: value.Length is 0 || string.Equals(value, TrueValue, StringComparison.OrdinalIgnoreCase), out message);
        }

        if (name.StartsWith("AnalysisMode", StringComparison.OrdinalIgnoreCase))
        {
            return SetValueMessage(name, value,
                allowed: value.Length is 0 || value.Equals(AllValue, StringComparison.OrdinalIgnoreCase), out message);
        }

        if (!name.Equals("AnalysisLevel", StringComparison.OrdinalIgnoreCase)
            && name.StartsWith("AnalysisLevel", StringComparison.OrdinalIgnoreCase))
        {
            return SetValueMessage(name, value,
                allowed: value.Length is 0 || string.Equals(value, expectedAnalysisLevel, StringComparison.OrdinalIgnoreCase),
                out message);
        }

        message = null;
        return false;
    }

    // The answer of one bypass branch: no message when the value is allowed,
    // else the finding's message, the value neutralised so a multi-line value
    // cannot break a report line.
    private static bool SetValueMessage(string name, string value, bool allowed, out string? message)
    {
        message = allowed ? null : $"{name} is '{UntrustedSpellingNote.Neutralise(value)}'";
        return !allowed;
    }

    private static void EmitBuildPropertyFinding(CheckState state, CompiledProject project,
        string name, string message, string? expectedAnalysisLevel,
        BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        ScanResult result = ScanBuildFilesForProperty(state, project, name, message, expectedAnalysisLevel, cache, groups);
        if (result.FoundAnyLocation)
        {
            return;
        }

        MaybeEmitFallbackAtProjectFile(state, project, name, result.InTreeExemptLineExists, message, cache, groups);
    }

    // Walk every build file looking for a line that sets `name`; emit a SY-BUILDPROP finding
    // for any non-exempt, non-value-allowed line. Returns whether any line emitted a finding
    // (which skips the project-file fallback) and whether an in-tree exempt line existed
    // (which decides whether the fallback is skipped for the package-self properties).
    private static ScanResult ScanBuildFilesForProperty(CheckState state, CompiledProject project,
        string name, string message, string? expectedAnalysisLevel,
        BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        bool foundAnyLocation = false;
        bool inTreeExemptLineExists = false;
        foreach (string file in cache.GetBuildFiles())
        {
            BuildFileIndex index = cache.GetBuildFileIndex(file);
            IReadOnlyList<(int Line, int Column)>? opens = index.ElementOpens.GetValueOrDefault(name);
            if (opens is null)
            {
                continue;
            }

            if (IsExemptForProperty(state, name, file))
            {
                // The in-tree self build (Directory.Build.props, Sy11a.Analyzers.csproj,
                // Sy11a.SdkHelper.props, buildTransitive/*) sets the package's own
                // properties so the build can succeed. With --self-policy the line is
                // trusted; the recorded value's source decides whether anything else
                // needs to be reported at the project file.
                inTreeExemptLineExists = true;
                continue;
            }

            // Every element is read, each at its own column: MSBuild lets the
            // last of two elements on one line win, so the first one's text
            // alone would hide the weakening one behind it. A line gets one
            // finding, at its first weakening element.
            int flaggedLine = 0;
            foreach ((int lineNumber, int column) in opens)
            {
                if (lineNumber == flaggedLine
                    || !IsWeakeningElement(cache, file, lineNumber, column, name, expectedAnalysisLevel))
                {
                    continue;
                }

                BypassScanner.AddFinding(groups, BuildPropRuleId, message, state.RepositoryRoot, file, lineNumber, column, project);
                flaggedLine = lineNumber;
                foundAnyLocation = true;
            }
        }

        return new ScanResult(foundAnyLocation, inTreeExemptLineExists);
    }

    // Per M4 fix 3 finding 2: the self-policy exemption is the conjunction of three
    // conditions, NOT a per-file property. A property never declared exempt disables
    // the in-tree file exemption regardless of where it lives.
    private static bool IsExemptForProperty(CheckState state, string name, string file)
    {
        return state.SelfPolicy
            && PackageSelfProperties.Contains(name)
            && IsExemptInTreeBuildFile(state, file);
    }

    // Whether the element that opens at the column sets a value the policy
    // does not allow; an element whose value is unknown is anchored.
    private static bool IsWeakeningElement(BypassFileCache cache, string file, int lineNumber, int column,
        string name, string? expectedAnalysisLevel)
    {
        string? text = ExtractElementText(cache, file, lineNumber - 1, column, name);
        return text is null || !IsAllowedBuildPropValue(name, text, expectedAnalysisLevel);
    }

    // After no in-tree build-file line emitted a finding, decide whether to fall back at
    // the project file (the SY-BUILDPROP signal for "the value was set outside the
    // repository's build files"). See the comment block in ScanBuildFilesForProperty for
    // why the per-property exemptions are structured as they are.
    //
    // T2b: the fallback's location is every <Import> element that could have
    // pulled in the file the value was set in when that file cannot hold a
    // finding (BypassFileCache.ImportAnchors), the project file line 1
    // otherwise.
    //
    // Per M4 fix 7 finding 3: do not skip the fallback for every name in
    // DisallowedRepoBuildProperties; only skip it when the recorded value is exactly
    // what the trusted package / lint's targets would set, so a consumer that sets
    // the value to something else (e.g. a different packages root, or a wrong
    // Sy11aAnalyzersPackageDir) still gets SY-BUILDPROP. NETCoreSdkVersion is
    // judged by SY-SDK, so the fallback is suppressed here.
    private static void MaybeEmitFallbackAtProjectFile(CheckState state, CompiledProject project,
        string name, bool inTreeExemptLineExists, string message, BypassFileCache cache,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (state.SelfPolicy && PackageSelfProperties.Contains(name) && inTreeExemptLineExists)
        {
            return;
        }

        if (IsFallbackSuppressedByTrustedValue(state, project, name))
        {
            return;
        }

        BypassScanner.AddProjectFileFallback(state.RepositoryRoot, project, BuildPropRuleId, message, cache, groups);
    }

    // Skip the project-file fallback only when the recorded value is what the
    // trusted source sets. Returns true for a property that the trusted source
    // never sets, or for a value the trusted source would not produce.
    private static bool IsFallbackSuppressedByTrustedValue(CheckState state, CompiledProject project, string name)
    {
        string value = project.Properties.TryGetValue(name, out string? v) ? v : string.Empty;

        return name switch
        {
            // Trusted value: the lint-side trusted location (cache or in-tree,
            // with matching hashes for the in-tree case via
            // PackageLocation.IsTrustedPackageDir). Per M4 fix 21 item 3: a
            // recorded empty value is the older package-version shape (no
            // markers set); SY-NOPOLICY / "globalconfig is not applied" already
            // covers it, so no fallback emission. A non-empty wrong value still
            // emits. Profile mode (0006 R-023) adds the verified inject copy.
            "Sy11aAnalyzersPackageDir" => string.IsNullOrEmpty(value)
                || PackageLocation.IsTrustedPackageDir(state.Trust, state.RepositoryRoot, state.SelfPolicy, project, value, state.Inject),
            "Sy11aAnalyzersVersion" => string.IsNullOrEmpty(value)
                || (!string.IsNullOrEmpty(AuditedSdk.PackageVersion)
                    && string.Equals(value, AuditedSdk.PackageVersion, StringComparison.OrdinalIgnoreCase)),
            "Sy11aAuditedSdkVersion" => string.IsNullOrEmpty(value)
                || (!string.IsNullOrEmpty(AuditedSdk.Version)
                    && string.Equals(value, AuditedSdk.Version, StringComparison.OrdinalIgnoreCase)),
            // Roots: equality with the lint-side value, ignoring a trailing slash
            // (the build records the path verbatim, the lint-side root is trimmed
            // by TrustRoots.ValidateRoot).
            "NuGetPackageRoot" => IsSameTrustRoot(value, state.Trust.PackagesRoot),
            "NetCoreRoot" => IsSameTrustRoot(value, state.Trust.NetCoreRoot),
            // Judged by SY-SDK (RepositoryChecks.ScanSdkBand); the build's
            // MSBuild SDK version is the source of truth. Suppress the
            // fallback here so a record at the project file does not
            // double-report the same condition.
            "NETCoreSdkVersion" => true,
            "RestorePackagesPath" => value.Length is 0,
            _ => false,
        };
    }

    private static bool IsSameTrustRoot(string? value, string? trustedRoot)
    {
        return !string.IsNullOrEmpty(value)
            && !PathHelper.HasUntrustedSpelling(value)
            && !string.IsNullOrEmpty(trustedRoot)
            && string.Equals(
                TrimTrailing(PathHelper.NormalizeAbsolute(value)),
                TrimTrailing(PathHelper.NormalizeAbsolute(trustedRoot)),
                TrustRoots.PathComparison);
    }

    private static string TrimTrailing(string path)
    {
        return path.Length > 0 && path[^1] == '/'
            ? path[..^1]
            : path;
    }

    private readonly record struct ScanResult(bool FoundAnyLocation, bool InTreeExemptLineExists);

    // The self-policy gate every in-tree exemption shares: outside --self-policy,
    // or with no repository root recorded, no in-tree file is exempt.
    private static bool InTreeExemptionApplies(CheckState state)
        => state.SelfPolicy && !string.IsNullOrEmpty(state.RepositoryRoot);

    // Per M4 fix 3 finding 2 + M4 review 5 finding 3: the self-policy exemption
    // is restricted to lines in exactly four files, full-path equality (OS-
    // aware), no substring matching:
    //   <repositoryRoot>/Directory.Build.props
    //   <repositoryRoot>/src/Sy11a.Analyzers/Sy11a.Analyzers.csproj
    //   <repositoryRoot>/src/Sy11a.Analyzers/Sy11a.SdkHelper.props
    //   <repositoryRoot>/src/Sy11a.Analyzers/buildTransitive/<file>  (depth 1 only)
    // The broader IsUnderInTreeSourceRoot / Directory.Packages.props entries of
    // M4 fix 16 are dropped: the package's own test fixtures are no longer
    // trusted wholesale, only files matching the patterns above. The lint
    // targets file and the lint csproj are added separately with hit filters
    // (see IsLintTargetsFileWithByteMatch and IsExemptedLintCsprojBuildFile).
    private static bool IsExemptInTreeBuildFile(CheckState state, string file)
    {
        if (!InTreeExemptionApplies(state))
        {
            return false;
        }

        string normalizedFile = PathHelper.NormalizeAbsolute(file);
        string normalizedRoot = PathHelper.NormalizeAbsolute(state.RepositoryRoot);

        // <repositoryRoot>/Directory.Build.props
        string directoryBuildProps = PathHelper.NormalizeAbsolute(Path.Combine(normalizedRoot, RootDirectoryBuildProps));
        if (string.Equals(normalizedFile, directoryBuildProps, TrustRoots.PathComparison))
        {
            return true;
        }

        string sy11aAnalyzersRoot = PathHelper.NormalizeAbsolute(Path.Combine(normalizedRoot, "src", "Sy11a.Analyzers"));

        // <repositoryRoot>/src/Sy11a.Analyzers/Sy11a.Analyzers.csproj
        string sy11aAnalyzersCsproj = PathHelper.NormalizeAbsolute(Path.Combine(sy11aAnalyzersRoot, "Sy11a.Analyzers.csproj"));
        if (string.Equals(normalizedFile, sy11aAnalyzersCsproj, TrustRoots.PathComparison))
        {
            return true;
        }

        // <repositoryRoot>/src/Sy11a.Analyzers/Sy11a.SdkHelper.props
        string sy11aSdkHelper = PathHelper.NormalizeAbsolute(Path.Combine(sy11aAnalyzersRoot, "Sy11a.SdkHelper.props"));
        if (string.Equals(normalizedFile, sy11aSdkHelper, TrustRoots.PathComparison))
        {
            return true;
        }

        // <repositoryRoot>/src/Sy11a.Analyzers/buildTransitive/<file> (depth 1 only)
        string buildTransitivePrefix = sy11aAnalyzersRoot + "/buildTransitive/";
        if (!normalizedFile.StartsWith(buildTransitivePrefix, TrustRoots.PathComparison))
        {
            return false;
        }

        string remainder = normalizedFile[buildTransitivePrefix.Length..];
        return remainder.Length > 0 && remainder.IndexOf('/', StringComparison.Ordinal) < 0;
    }

    // Per M4 review 5 finding 3 + M4 review 6 finding 1: tracked
    // src/Sy11a.Lint/Sy11a.Lint.csproj is exempt from the XML stop-gap scan in
    // ScanRepoStopGapFile for the narrower set of gate-token hits it actually
    // uses (IsExemptedLintCsprojHit): `sy11a-lint` (lines 9 and 65),
    // `_Sy11aLintComputeContentHashes` (line 42) and `Sy11aAuditedSdkVersion`
    // (line 57). Everything else in the file is still scanned. Outside
    // --self-policy, or for a custom copy at the tracked path, the exemption is
    // off.
    internal static bool IsExemptedLintCsprojBuildFile(CheckState state, string file)
    {
        if (!InTreeExemptionApplies(state))
        {
            return false;
        }

        string normalizedFile = PathHelper.NormalizeAbsolute(file);
        string normalizedRoot = PathHelper.NormalizeAbsolute(state.RepositoryRoot);
        string expected = PathHelper.NormalizeAbsolute(Path.Combine(normalizedRoot, "src", "Sy11a.Lint", "Sy11a.Lint.csproj"));
        if (!string.Equals(normalizedFile, expected, TrustRoots.PathComparison))
        {
            return false;
        }

        return state.Tracked.IsTracked(normalizedFile);
    }

    // Whether the element's value is one the policy allows. #1246 ruling 3:
    // the value is compared untrimmed, the way the build evidence records it
    // and MSBuild compares it in a Condition, so a padded safe value (a space
    // around true, a value over several lines, `&#32;true`, `&#160;true`) is
    // not safe and its element is the finding's location. The false branch
    // trims, because there the match produces the finding.
    private static bool IsAllowedBuildPropValue(string name, string text, string? expectedAnalysisLevel)
    {
        if (DisallowedRepoBuildProperties.Contains(name))
        {
            // No value is allowed in a build file.
            return false;
        }

        if (PackageProperties.TryGetValue(name, out string? policyValue))
        {
            return string.Equals(text, policyValue, StringComparison.OrdinalIgnoreCase);
        }

        if (_falseBypassProperties.Contains(name))
        {
            return !string.Equals(text.Trim(), FalseValue, StringComparison.OrdinalIgnoreCase);
        }

        if (_emptyOrTrueBypassProperties.Contains(name))
        {
            return text.Length is 0 || string.Equals(text, TrueValue, StringComparison.OrdinalIgnoreCase);
        }

        if (name.StartsWith("AnalysisMode", StringComparison.OrdinalIgnoreCase))
        {
            return text.Length is 0 || text.Equals(AllValue, StringComparison.OrdinalIgnoreCase);
        }

        return IsAnalysisLevelCategory(name, text, expectedAnalysisLevel);
    }

    private static bool IsAnalysisLevelCategory(string name, string text, string? expectedAnalysisLevel)
    {
        if (name.Equals("AnalysisLevel", StringComparison.OrdinalIgnoreCase)
            || !name.StartsWith("AnalysisLevel", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return text.Length > 0
            && string.Equals(text, expectedAnalysisLevel, StringComparison.OrdinalIgnoreCase);
    }

    // The value of the element whose open tag starts at `openColumn` on the
    // line, the value MSBuild evaluates (ElementTextReader): read from the
    // open tag over the lines of the element, no line further. A
    // self-closing element's value is empty. null when the value is unknown
    // (the element never closes, its content opens it again, a reference
    // does not decode) or the line is not in the file: the caller takes the
    // strict side. Internal: RepositoryChecks reads
    // <CentralPackageVersionOverrideEnabled> the same way.
    internal static string? ExtractElementText(BypassFileCache cache, string file, int lineIndex, int openColumn,
        string name)
    {
        ElementTextReader reader = new(name, cache.GetBuildFileIndex(file).MentionsXmlSpace);
        int start = openColumn - 1;
        int index = lineIndex;
        string? line = cache.GetBuildFileLine(file, index);
        while (line is not null && !reader.Feed(line, start))
        {
            start = 0;
            index++;
            line = cache.GetBuildFileLine(file, index);
        }

        return reader.Value;
    }

    // The first of the inside lines that comes after the line of the open
    // tag: the inside lines are sorted, so the search is a binary one. A
    // file with N elements of the same name would otherwise make every open
    // walk the N lines that come before it. Internal: RepositoryChecks walks
    // the inside lines of a <PackageReference> from here.
    internal static int FirstInsideLineAfter(IReadOnlyList<int> insideLineNumbers, int openLineNumber)
    {
        int low = 0;
        int high = insideLineNumbers.Count;
        while (low < high)
        {
            int mid = low + ((high - low) / 2);
            if (insideLineNumbers[mid] <= openLineNumber)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    internal static int FindElementOpenColumnInLine(string line, string name)
    {
        string search = "<" + name;
        int idx = line.IndexOf(search, StringComparison.OrdinalIgnoreCase);
        while (idx >= 0)
        {
            int after = idx + search.Length;
            if (IsNameTerminator(line, after))
            {
                return idx + 1;
            }

            idx = line.IndexOf(search, after, StringComparison.OrdinalIgnoreCase);
        }

        return -1;
    }

    // What may follow the name of an element: the end of the tag (`>`), the
    // self-closing slash (`/`) or whitespace - the attributes and the end of
    // the tag may sit on the next lines. The end of the line terminates the
    // name too: an element whose name is the last thing on its line
    // (<Sy11aTestTier\n  >small</Sy11aTestTier>) is a legal element MSBuild
    // evaluates, and its name is complete there.
    internal static bool IsNameTerminator(string line, int after)
        => after >= line.Length || line[after] is '>' or '/' || char.IsWhiteSpace(line[after]);

    internal static int FindTagEnd(string line, int openStart)
    {
        bool inString = false;
        char stringChar = '\0';
        return FindTagEndInLine(line, openStart, ref inString, ref stringChar);
    }

    // The end of a tag in one line, with the quote state carried in and out:
    // a '>' inside a quoted attribute value does not close the tag, and a
    // quoted value may run over the line break (the state then says the
    // value is still open on the next line). XML has no backslash escape: a
    // quote closes the value it is in whatever comes before it.
    internal static int FindTagEndInLine(string line, int openStart, ref bool inString, ref char stringChar)
        => FindTagEndInLine(line, openStart, line.Length, ref inString, ref stringChar);

    // The same search, up to `limit` (exclusive): -1 when no '>' stands
    // before it.
    internal static int FindTagEndInLine(string line, int openStart, int limit, ref bool inString, ref char stringChar)
    {
        for (int i = openStart; i < limit; i++)
        {
            char c = line[i];
            if (inString)
            {
                if (c == stringChar)
                {
                    inString = false;
                }
                continue;
            }

            if (c is '"' or '\'')
            {
                inString = true;
                stringChar = c;
                continue;
            }

            if (c == '>')
            {
                return i;
            }
        }

        return -1;
    }

    private static string? TryGetProperty(CompiledProject project, string name)
        => project.Properties.TryGetValue(name, out string? value) ? value : null;

    private static HashSet<string> CollectGatedIds(IReadOnlyList<string> entries, RuleCatalog catalog)
    {
        HashSet<string> result = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string entry in entries)
        {
            foreach (string part in entry.Split(','))
            {
                string id = part.Trim().ToUpperInvariant();
                if (id.Length is 0)
                {
                    continue;
                }

                if (catalog.IsGated(id))
                {
                    _ = result.Add(id);
                }
            }
        }

        return result;
    }

    // The column of the id on the line, spelled plainly or with entity
    // references (&#67;A1031): MSBuild decodes them, so the decoded line is
    // searched too and the hit is placed at the column it comes from.
    private static int FindIdColumn(string line, string id)
    {
        int column = FindWholeWordColumn(line, id);
        if (column >= 0 || !line.Contains('&', StringComparison.Ordinal))
        {
            return column;
        }

        List<int> sources = [];
        string decoded = XmlEntityText.DecodeLine(line, sources);
        int decodedColumn = FindWholeWordColumn(decoded, id);
        return decodedColumn < 0 ? -1 : sources[decodedColumn - 1] + 1;
    }

    private static int FindWholeWordColumn(string line, string id)
    {
        int idx = line.IndexOf(id, StringComparison.OrdinalIgnoreCase);
        while (idx >= 0)
        {
            bool startOk = idx is 0 || !IsWordChar(line[idx - 1]);
            bool endOk = idx + id.Length >= line.Length || !IsWordChar(line[idx + id.Length]);
            if (startOk && endOk)
            {
                return idx + 1;
            }

            idx = line.IndexOf(id, idx + id.Length, StringComparison.OrdinalIgnoreCase);
        }

        return -1;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private sealed class NoWarnFileState
    {
        public NoWarnFileState(string file) => File = file;

        public string File { get; }
        public List<NoWarnElementState> Known { get; } = [];
        public List<NoWarnElementState> Unknown { get; } = [];
        public Dictionary<string, List<(int Line, int Column)>> Hits { get; } =
            [with(StringComparer.OrdinalIgnoreCase)];
    }

    private sealed class NoWarnElementState
    {
        public NoWarnElementState(string file, int line, int column,
            (int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn) span)
        {
            File = file;
            Line = line;
            Column = column;
            Span = span;
        }

        public string File { get; }
        public int Line { get; }
        public int Column { get; }
        public (int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn) Span { get; }
        public HashSet<string> Listed { get; } = [with(StringComparer.OrdinalIgnoreCase)];
    }
}
