using Sy11a.Gate;

namespace Sy11a.Lint.Report;

internal static class ReportBuilder
{
    private const string SuppressRuleId = "SY-SUPPRESS";
    private const string SuppressLevel = "error";
    private const string PragmaDirective = "Pragma Directive";
    private const string SuppressMessageAttribute = "SuppressMessageAttribute";
    private const string DiagnosticSuppressorPrefix = "DiagnosticSuppressor ";
    private const string SuppressionIdMarker = "Suppression Id: ";

    // Decision 0009 "Failure": the one built-in note finding. Per maintainer
    // rule (2026-10-18) it is the only finding that never affects the exit
    // code; it is never in BypassRules and nothing keys on Level.
    internal const string SandboxNoteRuleId = "SY-SANDBOX";

    public static CheckReport Build(string repositoryRoot, IReadOnlyList<CompiledProject> projects,
        IReadOnlyList<ToolProblem> extraProblems, RuleCatalog? catalog = null,
        TrackedFiles? trackedFiles = null,
        TrustRoots? trust = null,
        bool selfPolicy = false,
        PackageSignatureTrust.Cache? signatureTrust = null,
        Sy11a.Gate.BuildEvidence? evidence = null,
        string runDir = "",
        InjectPolicy? inject = null,
        CompilerAuditSource auditSource = CompilerAuditSource.Dotnet,
        string? msBuildRoot = null,
        bool unsandboxedPlatform = false,
        ConfigFileSnapshot? configFiles = null,
        string? layoutRoot = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? projectDependents = null,
        IReadOnlyList<CompiledProject>? layoutProjects = null,
        bool requireCompileTimeHashes = false)
    {
        catalog ??= EmbeddedRuleCatalog.Value;
        List<ToolProblem> problems = [.. extraProblems];
        AddLintHealthToolProblems(problems);

        List<string> sourceLogs = [with(projects.Count)];
        Dictionary<string, RuleInfo> rulesById = [with(StringComparer.Ordinal)];
        Dictionary<FindingKey, Accumulator> groups = [];

        TrackedFiles tracked = trackedFiles ?? TrackedFiles.Unavailable;
        TrustRoots trustValue = trust ?? PlaceholderTrustRoots();

        CheckState state = new(repositoryRoot, trustValue, selfPolicy, tracked, signatureTrust, evidence, inject,
            ConfigFiles: configFiles, LayoutRoot: layoutRoot, ProjectDependents: projectDependents,
            RequireCompileTimeHashes: requireCompileTimeHashes);

        ApplyEvidenceChecks(evidence, trustValue, projects, groups, repositoryRoot, runDir, problems, auditSource, msBuildRoot);

        Dictionary<(string Path, string TargetFramework), List<BuildEvidenceDiagnostic>> diagnosticsByProject =
            evidence is not null
                ? EvidenceCrossCheck.IndexDiagnosticsByProject(evidence)
                : [];

        foreach (CompiledProject project in projects)
        {
            ProcessProject(project, repositoryRoot, sourceLogs, evidence, diagnosticsByProject, problems,
                state, rulesById, groups, catalog);
        }

        BypassScanner.ScanAll(state, projects, catalog, groups);

        RepositoryChecks.ScanAll(state, projects, groups);

        // A null layout set means the layout rule judges the same projects as every other check.
        LayoutChecks.ScanAll(state, layoutProjects ?? projects, groups);

        List<Finding> findings = BuildFindings(groups);
        List<RuleInfo> rules = BuildRuleList(rulesById, findings, catalog);

        // maintainer rule (2026-10-18): status and exit code are computed from
        // the findings BEFORE the sandbox note exists - the SY-SANDBOX note is
        // the one built-in finding that never changes the exit code (decision
        // 0009 "Failure"). Nothing may key on Level: no config key,
        // globalconfig severity, consumer setting or SARIF level can make any
        // other finding a note, so this is keyed on the parameter only.
        CheckStatus status = StatusOf(problems.Count, findings.Count);

        int exitCode = CheckExitCodes.For(status);

        if (unsandboxedPlatform)
        {
            AddSandboxNote(findings, rules);
        }

        return new CheckReport(status, exitCode, rules, findings, problems, sourceLogs);
    }

    // The report status, computed exactly as before the sandbox note existed:
    // problems win (exit 2), then findings (exit 1), then clean (exit 0).
    private static CheckStatus StatusOf(int problemCount, int findingCount)
    {
        if (problemCount > 0)
        {
            return CheckStatus.Error;
        }

        if (findingCount > 0)
        {
            return CheckStatus.Findings;
        }

        return CheckStatus.Clean;
    }

    private static void AddSandboxNote(List<Finding> findings, List<RuleInfo> rules)
    {
        findings.Add(new Finding(
            RuleId: SandboxNoteRuleId,
            Level: "note",
            Message: "the build ran unsandboxed on this platform (sandbox: none (platform)); only the hash checks guard the trusted analyzers",
            Path: string.Empty,
            StartLine: 0,
            StartColumn: 0,
            EndLine: 0,
            EndColumn: 0,
            Projects: [],
            TargetFrameworks: []));

        rules.Add(new RuleInfo(
            SandboxNoteRuleId,
            "The build ran without the gate's sandbox",
            FullDescription: null,
            HelpUri: null,
            Why: "on this platform the build under check can swap a trusted analyzer and restore it before the report; only the hash checks guard it (decision 0009).",
            Do: "run the gate on Linux with bubblewrap for a sandboxed build.",
            Not: "reading a report without a `sandbox: bwrap` line as a sandboxed run"));
    }

    // Per M7 (T72): the compiler, Csc-task, and ErrorLog checks read the logger's
    // BuildEvidence (Csc inputs, task assembly location, command line, ErrorLog
    // path) and emit SY-BUILDPROP findings at the project file, like the M4
    // stop-gaps. The logger/SARIF cross-check is per-project and runs below.
    //
    // 0006 step 2 round msbuild (R-002): the compiler source + MSBuild root
    // thread through here. Dotnet uses the audited SDK as the compiler pin;
    // msbuild uses the resolved MSBuild directory (MsBuildResolver). The
    // default is CompilerAuditSource.Dotnet / null, so every pre-msbuild
    // caller sees no change. The caller (Sy11a.Lint.Check /
    // Sy11a.Lint.Cli.Profile) maps Sy11a.Gate.Workspace.BuildTool onto
    // CompilerAuditSource at the boundary; the Report layer never
    // references the workspace enum directly (SYA0001, tool-layering
    // rule). The problems list is the run-level ToolProblem list
    // CompilerChecks appends to when msbuild has no resolvable root: a
    // single SY-WORKSPACE per run (the run is incomplete; the check
    // cannot be performed at all). Per-project failures still emit
    // findings.
    private static void ApplyEvidenceChecks(Sy11a.Gate.BuildEvidence? evidence, TrustRoots trustValue,
        IReadOnlyList<CompiledProject> projects,
        Dictionary<FindingKey, Accumulator> groups,
        string repositoryRoot, string runDir,
        List<ToolProblem> problems,
        CompilerAuditSource auditSource = CompilerAuditSource.Dotnet,
        string? msBuildRoot = null)
    {
        if (evidence is null)
        {
            return;
        }

        CompilerChecks.CheckAll(trustValue, evidence, projects, groups, repositoryRoot, runDir, problems, auditSource, msBuildRoot);
    }

    private static void ProcessProject(CompiledProject project, string repositoryRoot,
        List<string> sourceLogs,
        Sy11a.Gate.BuildEvidence? evidence,
        Dictionary<(string Path, string TargetFramework), List<BuildEvidenceDiagnostic>> diagnosticsByProject,
        List<ToolProblem> problems, CheckState state,
        Dictionary<string, RuleInfo> rulesById, Dictionary<FindingKey, Accumulator> groups,
        RuleCatalog catalog)
    {
        string relPath = PathHelper.ToRepoRelative(project.SarifPath, repositoryRoot);
        sourceLogs.Add(relPath);

        SarifRoot? root = SarifLogReader.Read(project, problems);
        if (root is null)
        {
            return;
        }

        // Skip the cross-check when there is no record: the BuildEvidenceReader
        // already reported SY-BUILDLOG and the SARIF would be compared against an
        // empty logger set, raising a false SY-EVIDENCE for every finding.
        if (evidence is not null)
        {
            EvidenceCrossCheck.CheckProject(project, root, diagnosticsByProject, problems);
        }

        ProcessSarifRoot(root, project, state, rulesById, groups, problems, catalog);
    }

    // Per M4 review 2 nit 5: a missing audited SDK or embedded package version is a tool
    // problem (exit 2), not a finding (exit 1). The lint's own Error in Sy11a.Lint.csproj
    // would fail the build before this runs, so this is a defensive catch for hand-edited
    // metadata; in that case the operator sees a tool problem regardless of the scanner
    // output.
    private static void AddLintHealthToolProblems(List<ToolProblem> problems)
    {
        (string Value, string Name)[] missing =
        [
            (AuditedSdk.Version, "Sy11aAuditedSdkVersion"),
            (AuditedSdk.PackageVersion, "Sy11aPackageVersion"),
        ];

        foreach ((string value, string name) in missing)
        {
            if (!string.IsNullOrEmpty(value))
            {
                continue;
            }

            problems.Add(new ToolProblem("SY-MANIFEST",
                $"sy11a-lint has no embedded {name}; rebuild sy11a-lint against the current package"));
        }
    }

    // The test paths do not run the check command and therefore have no real build working
    // directory or trust roots; every analyzer in those tests must be considered foreign so
    // the per-project decisions fail closed. Production paths always pass a real TrustRoots.
    private static TrustRoots PlaceholderTrustRoots() =>
        new(packagesRoot: "/.sy11a.lint.unset/packages", netCoreRoot: "/.sy11a.lint.unset/netcore", sdkVersion: null, repositoryRoot: string.Empty);

    private static void ProcessSarifRoot(SarifRoot root, CompiledProject project, CheckState state,
        Dictionary<string, RuleInfo> rulesById, Dictionary<FindingKey, Accumulator> groups,
        List<ToolProblem> problems, RuleCatalog catalog)
    {
        if (root.Runs is null)
        {
            problems.Add(new ToolProblem("SY-NOSARIF",
                UntrustedSpellingNote.Neutralise($"{project.ProjectName} ({project.TargetFramework}): empty SARIF log")));
            return;
        }

        // Per R-022: the compiler run's tool.driver.version must be at least
        // Roslyn 4.8.0 (the compiler of Visual Studio 2022 17.8). Below it,
        // missing or unparsable, the run reports SY-ROSLYN, named once per
        // distinct version rather than once per project. 0001's audited SDK
        // band ships Roslyn 5.x so no audit builds trip this; profile mode is
        // gated by the same compiler regardless. The run's own rules and
        // results are skipped when the version fails the floor: the engine
        // is untrusted, so its findings are not in the report. Per review 9
        // finding 9: the "already reported" set lives on CheckState so 30
        // projects that carry the same unknown version produce one SY-ROSLYN,
        // not 30.
        foreach (SarifRun run in root.Runs)
        {
            string? driverVersion = run.Tool?.Driver?.Version;
            Version? parsed = RoslynFloor.Parse(driverVersion);
            if (parsed is null || parsed < RoslynFloor.Minimum)
            {
                string found = parsed?.ToString() ?? "unknown";
                if (state.ReportedCompilerVersions.Add(found))
                {
                    problems.Add(new ToolProblem("SY-ROSLYN",
                        $"the compiler is Roslyn {found}, below the minimum {RoslynFloor.VersionString} (Visual Studio 2022 17.8)"));
                }
                continue;
            }

            CollectRunRules(run, rulesById);
            CollectRunResults(run, project, state, rulesById, groups, problems, catalog);
        }
    }

    private static void CollectRunRules(SarifRun run, Dictionary<string, RuleInfo> rulesById)
    {
        if (run.Tool?.Driver?.Rules is not { } runRules)
        {
            return;
        }

        foreach (SarifRule rule in runRules)
        {
            if (string.IsNullOrEmpty(rule.Id) || rulesById.ContainsKey(rule.Id))
            {
                continue;
            }

            rulesById[rule.Id] = new RuleInfo(
                rule.Id,
                !string.IsNullOrEmpty(rule.ShortDescription?.Text) ? rule.ShortDescription.Text : rule.Id,
                string.IsNullOrEmpty(rule.FullDescription?.Text) ? null : rule.FullDescription.Text,
                ParseHelpUri(string.IsNullOrEmpty(rule.HelpUri) ? null : rule.HelpUri),
                Why: null,
                Do: null,
                Not: null);
        }
    }

    private static void CollectRunResults(SarifRun run, CompiledProject project, CheckState state,
        Dictionary<string, RuleInfo> rulesById, Dictionary<FindingKey, Accumulator> groups,
        List<ToolProblem> problems, RuleCatalog catalog)
    {
        if (run.Results is null)
        {
            return;
        }

        foreach (SarifResult result in run.Results)
        {
            ProcessResult(result, project, state, rulesById, groups, problems, catalog);
        }
    }

    private static void ProcessResult(SarifResult result, CompiledProject project, CheckState state,
        Dictionary<string, RuleInfo> rulesById, Dictionary<FindingKey, Accumulator> groups,
        List<ToolProblem> problems, RuleCatalog catalog)
    {
        string ruleId = result.RuleId ?? string.Empty;

        if (IsToolFailureRule(ruleId))
        {
            string msg = result.Message?.Text ?? string.Empty;
            problems.Add(new ToolProblem(ruleId,
                UntrustedSpellingNote.Neutralise($"{project.ProjectName} ({project.TargetFramework}): {msg}")));
            return;
        }

        if (result.Suppressions is { Count: > 0 })
        {
            if (!catalog.IsGated(ruleId))
            {
                return;
            }

            SarifSuppression? chosen = FirstForeignSuppression(ruleId, result.Suppressions, state, project);
            if (chosen is null)
            {
                return;
            }

            RecordSuppressionFinding(chosen, ruleId, result, project, state, groups);
            return;
        }

        string level = string.IsNullOrEmpty(result.Level) ? "warning" : result.Level;
        if (level is not "error" and not "warning")
        {
            return;
        }

        LocationParts loc = ExtractLocation(result, state.RepositoryRoot);
        string message = result.Message?.Text ?? string.Empty;

        AddToGroup(groups, ruleId, level, message, loc.Path,
            loc.StartLine, loc.StartColumn, loc.EndLine, loc.EndColumn, project);

        if (string.IsNullOrEmpty(ruleId) || rulesById.ContainsKey(ruleId))
        {
            return;
        }

        rulesById[ruleId] = new RuleInfo(ruleId, ruleId, FullDescription: null, HelpUri: null, Why: null, Do: null, Not: null);
    }

    private static SarifSuppression? FirstForeignSuppression(string ruleId, IReadOnlyList<SarifSuppression> suppressions,
        CheckState state, CompiledProject project)
    {
        foreach (SarifSuppression suppression in suppressions)
        {
            if (IsPackageOwnSuppressor(ruleId, suppression, state, project))
            {
                continue;
            }

            return suppression;
        }

        return null;
    }

    private static bool IsPackageOwnSuppressor(string ruleId, SarifSuppression suppression,
        CheckState state, CompiledProject project)
    {
        string? type = suppression.Properties?.SuppressionType;
        if (type is null)
        {
            return false;
        }

        if (!type.StartsWith(DiagnosticSuppressorPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string? id = ExtractDiagnosticSuppressorId(type);
        return id is not null && SuppressorAllowlist.IsAllowed(state, project, id, ruleId);
    }

    private static string? ExtractDiagnosticSuppressorId(string suppressionType)
    {
        int markerAt = suppressionType.IndexOf(SuppressionIdMarker, StringComparison.Ordinal);
        if (markerAt < 0)
        {
            return null;
        }

        int idStart = markerAt + SuppressionIdMarker.Length;
        int commaAt = suppressionType.IndexOf(',', idStart, StringComparison.Ordinal);
        int idEnd = commaAt < 0 ? suppressionType.Length : commaAt;
        return suppressionType[idStart..idEnd].Trim();
    }

    private static string DescribeSuppression(SarifSuppression suppression)
    {
        string? type = suppression.Properties?.SuppressionType;
        if (type is null)
        {
            return suppression.Kind ?? "unknown";
        }

        if (type.StartsWith(DiagnosticSuppressorPrefix, StringComparison.Ordinal))
        {
            string? id = ExtractDiagnosticSuppressorId(type);
            return id is null ? type : $"DiagnosticSuppressor {id}";
        }

        if (string.Equals(type, PragmaDirective, StringComparison.Ordinal))
        {
            return "#pragma warning disable";
        }

        if (string.Equals(type, SuppressMessageAttribute, StringComparison.Ordinal))
        {
            return "[SuppressMessage]";
        }

        return type;
    }

    private static void RecordSuppressionFinding(SarifSuppression suppression, string ruleId,
        SarifResult result, CompiledProject project, CheckState state,
        Dictionary<FindingKey, Accumulator> groups)
    {
        LocationParts loc = ExtractLocation(result, state.RepositoryRoot);
        string message = BuildSuppressionMessage(suppression, ruleId, project, state);

        AddToGroup(groups, SuppressRuleId, SuppressLevel, message, loc.Path,
            loc.StartLine, loc.StartColumn, loc.EndLine, loc.EndColumn, project);
    }

    // The SY-SUPPRESS message naming the suppressor (existing form) plus, for an
    // allowlisted DiagnosticSuppressor whose exemption was refused, the reason:
    //   - SuppressorSourceNotTrusted: "... by DiagnosticSuppressor <id>; exemption
    //     refused: the suppressor's own source is not trusted"
    //   - ProjectLoadsUntrustedAnalyzer: "... by DiagnosticSuppressor <id>; exemption
    //     refused: the project loads an untrusted analyzer <path relative to the
    //     packages root or full path>". Per M4 fix 24, when the offending analyzer is
    //     one whose package was evaluated through its Microsoft author signature, the
    //     rendering names the package and the refusal reason: "<path (package <id>
    //     <version>: <reason>)>". Per #841, a raw path with an untrusted spelling
    //     names the spelling: "<path> (<reason>)". The angle brackets are part of the
    //     text GetRefusalReason returns. Every untrusted analyzer is named (#666),
    //     ordinal-sorted and joined by ", " on the one line.
    //   - NoVerdict (#1064): "... by DiagnosticSuppressor <id>; exemption refused:
    //     not judged: the signature verification could not run, see SY-TRUST". The
    //     analyzer the gate could not judge is not called untrusted - the gate has
    //     no verdict about it - and the suppression is not honoured either: the
    //     decision refuses it, and the run reports the SY-TRUST problem that kept
    //     the verification from running.
    // Other refusal kinds (NotAllowlisted, EmptyAnalyzerList, non-DiagnosticSuppressor
    // kinds like #pragma or [SuppressMessage]) keep the pre-existing form so the
    // SY-SUPPRESS message stays the same for them.
    private static string BuildSuppressionMessage(SarifSuppression suppression, string ruleId,
        CompiledProject project, CheckState state)
    {
        // #1221: the rule id and the suppressor id come from the SARIF log, and a custom analyzer controls its
        // descriptor ids: both go through the same neutralisation as an analyzer path, so neither can end the
        // line or close an inline code span.
        string baseMessage = $"{UntrustedSpellingNote.Neutralise(ruleId)} is suppressed by {UntrustedSpellingNote.Neutralise(DescribeSuppression(suppression))}";

        if (suppression.Properties?.SuppressionType is not { } type
            || !type.StartsWith(DiagnosticSuppressorPrefix, StringComparison.Ordinal))
        {
            return baseMessage;
        }

        string? id = ExtractDiagnosticSuppressorId(type);
        if (id is null)
        {
            return baseMessage;
        }

        SuppressorAllowlist.AllowlistResult reason =
            SuppressorAllowlist.GetRefusalReason(state, project, id, ruleId, out string? foreignAnalyzerPath);
        return reason switch
        {
            SuppressorAllowlist.AllowlistResult.SuppressorSourceNotTrusted
                => $"{baseMessage}; exemption refused: the suppressor's own source is not trusted"
                    + UntrustedSpellingNote.ForAnyOf(project.Analyzers, SuppressorAllowlist.SuppressorDllNames(id)),
            SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer
                => $"{baseMessage}; exemption refused: the project loads an untrusted analyzer {foreignAnalyzerPath}",
            SuppressorAllowlist.AllowlistResult.NoVerdict
                => $"{baseMessage}; exemption refused: not judged: the signature verification could not run, see SY-TRUST",
            _ => baseMessage,
        };
    }

    internal static void AddToGroup(
        Dictionary<FindingKey, Accumulator> groups,
        string ruleId, string level, string message, string path,
        int startLine, int startColumn, int endLine, int endColumn,
        CompiledProject project)
    {
        FindingKey key = new(ruleId, path, startLine, startColumn, endLine, endColumn, message);
        Accumulator acc = groups.TryGetValue(key, out Accumulator? existing)
            ? existing
            : groups[key] = new Accumulator(ruleId, level, message, path, startLine, startColumn, endLine, endColumn);

        _ = acc.Projects.Add(project.ProjectName);
        _ = acc.TargetFrameworks.Add(project.TargetFramework);
    }

    // A finding with no project attribution (one per run, like SY-SDKPIN and the lint-side
    // SY-SDK). The path can be an absolute or repository-relative path; pass an already-relative
    // path (or the empty string for a synthetic root finding).
    internal static void AddRunLevelFinding(
        Dictionary<FindingKey, Accumulator> groups,
        string ruleId, string level, string message, string path,
        int startLine, int startColumn)
    {
        FindingKey key = new(ruleId, path, startLine, startColumn, startLine, startColumn, message);
        if (groups.ContainsKey(key))
        {
            return;
        }

        Accumulator acc = new(ruleId, level, message, path, startLine, startColumn, startLine, startColumn);
        groups[key] = acc;
    }

    private static bool IsToolFailureRule(string ruleId) => ToolFailureRules.Contains(ruleId);

    private readonly record struct LocationParts(string Path, int StartLine, int StartColumn, int EndLine, int EndColumn);

    private static LocationParts ExtractLocation(SarifResult result, string repositoryRoot)
    {
        SarifPhysicalLocation? physLoc = FirstPhysicalLocation(result);
        return new LocationParts(
            ResolveLocationPath(physLoc, repositoryRoot),
            ResolvePosition(physLoc, region => region.StartLine),
            ResolvePosition(physLoc, region => region.StartColumn),
            ResolvePosition(physLoc, region => region.EndLine),
            ResolvePosition(physLoc, region => region.EndColumn));
    }

    private static SarifPhysicalLocation? FirstPhysicalLocation(SarifResult result)
    {
        SarifLocation? firstLoc = result.Locations is { Count: > 0 } ? result.Locations[0] : null;
        return firstLoc?.PhysicalLocation;
    }

    private static string ResolveLocationPath(SarifPhysicalLocation? physLoc, string repositoryRoot)
    {
        string? uriString = physLoc?.ArtifactLocation?.Uri;
        return string.IsNullOrEmpty(uriString)
            ? string.Empty
            : PathHelper.MakeRepoRelative(uriString, repositoryRoot);
    }

    // The region's start/end line and column: 0 when the location or the region is
    // missing (the SARIF reader may hand over a location without a region).
    private static int ResolvePosition(SarifPhysicalLocation? physLoc, Func<SarifRegion, int?> selector)
        => physLoc?.Region is { } region ? selector(region) ?? 0 : 0;

    private static List<Finding> BuildFindings(Dictionary<FindingKey, Accumulator> groups)
    {
        return [.. groups.Values
            .Select(a => new Finding(
                a.RuleId,
                a.Level,
                a.Message,
                a.Path,
                a.StartLine,
                a.StartColumn,
                a.EndLine,
                a.EndColumn,
                a.Projects.Order(StringComparer.Ordinal).ToList(),
                a.TargetFrameworks.Order(StringComparer.Ordinal).ToList()))
            .OrderBy(f => f.RuleId, StringComparer.Ordinal)
            .ThenBy(f => f.Path, StringComparer.Ordinal)
            .ThenBy(f => f.StartLine)
            .ThenBy(f => f.StartColumn),];
    }

    private static List<RuleInfo> BuildRuleList(Dictionary<string, RuleInfo> rulesById,
        List<Finding> findings, RuleCatalog catalog)
    {
        List<string> ruleIds = [.. findings.Select(f => f.RuleId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),];
        List<RuleInfo> rules = [with(ruleIds.Count)];
        foreach (string id in ruleIds)
        {
            if (BypassRules.TryGet(id, out RuleInfo? bypass))
            {
                rules.Add(bypass);
                continue;
            }

            RuleInfo rule = rulesById.TryGetValue(id, out RuleInfo? known) ? known : new RuleInfo(id, id, FullDescription: null, HelpUri: null, Why: null, Do: null, Not: null);
            rule = MergeCatalog(rule, id, catalog);
            rules.Add(rule);
        }
        return rules;
    }

    private static RuleInfo MergeCatalog(RuleInfo rule, string id, RuleCatalog catalog)
    {
        if (!catalog.TryGet(id, out CatalogRule? catalogRule))
        {
            return rule;
        }

        string title = !string.IsNullOrEmpty(catalogRule.Title) ? catalogRule.Title : rule.Title;
        string? description = !string.IsNullOrEmpty(catalogRule.Description) ? catalogRule.Description : rule.FullDescription;
        Uri? helpUri = catalogRule.HelpUri ?? rule.HelpUri;
        return new RuleInfo(rule.Id, title, description, helpUri,
            catalogRule.Why, catalogRule.Do, catalogRule.Not);
    }

    private static Uri? ParseHelpUri(string? value)
    {
        if (value is null)
        {
            return null;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ? uri : null;
    }

    internal readonly record struct FindingKey(
        string RuleId,
        string Path,
        int StartLine,
        int StartColumn,
        int EndLine,
        int EndColumn,
        string Message);

    internal sealed class Accumulator
    {
        public string RuleId { get; }
        public string Level { get; }
        public string Message { get; }
        public string Path { get; }
        public int StartLine { get; }
        public int StartColumn { get; }
        public int EndLine { get; }
        public int EndColumn { get; }
        public HashSet<string> Projects { get; } = [with(StringComparer.Ordinal)];
        public HashSet<string> TargetFrameworks { get; } = [with(StringComparer.Ordinal)];

        public Accumulator(string ruleId, string level, string message, string path,
            int startLine, int startColumn, int endLine, int endColumn)
        {
            RuleId = ruleId;
            Level = level;
            Message = message;
            Path = path;
            StartLine = startLine;
            StartColumn = startColumn;
            EndLine = endLine;
            EndColumn = endColumn;
        }
    }
}

