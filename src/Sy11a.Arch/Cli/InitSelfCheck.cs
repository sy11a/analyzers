using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Metrics;

namespace Sy11a.Arch.Cli;

// Self-check before writing (case 0004 Shape 4 step 8). The draft must
// parse cleanly, every collected use must decide Allowed, and every
// metric re-evaluation with the draft's debt must come back empty.
// Any failure is a bug in `init`; the first 20 reasons are listed.
//
// `profileMode` is true for `sy11a-arch init --workspace` (case 0006
// R-050a): the check then also runs the DependencyAnalyzer against the
// loaded compilations with the profile-mode signal set, so a cycle whose
// every edge is covered by a debt rule is not reported as SYA0003 (R-052).
// Normal mode (0003 R-070) does exactly what it did before the analyzer
// pass existed: it runs no DependencyAnalyzer at all. The signal
// itself is `build_property.Sy11aProfileMode = true`, added by
// InjectFileWriter to the inject's props for the user-facing build and
// reused here for the in-process compilations of sy11a-arch (R-050a
// last paragraph).
internal static class InitSelfCheck
{
    // `repositoryRoot` is the repository the draft belongs to; it is the
    // boundary of the depth of inheritance (the walk stops at the first
    // base from outside the repository, the rule the analyzer applies).
    // It is null when the caller does not know it: the boundary is then
    // unknown and every base is walked, as before the boundary existed.
    public static async Task<IReadOnlyList<string>> CheckAsync(LoadedSolution loaded, InitDraft draft, IReadOnlyList<Use> uses, bool profileMode, CancellationToken cancellationToken, string? repositoryRoot = null)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(uses);

        List<string> failures = [];

        string yaml = InitYamlWriter.Write(draft);
        ManifestParseResult parsed = ManifestParser.Parse("<draft>", SourceText.From(yaml));
        if (!parsed.Success)
        {
            foreach (ManifestProblem problem in parsed.Problems)
            {
                failures.Add("manifest does not parse: " + problem.Message);
                if (failures.Count >= 20)
                {
                    return failures;
                }
            }

            return failures;
        }

        RuleEngine engine = new(parsed.Manifest!);
        foreach (Use use in uses)
        {
            UseDecision decision = engine.Decide(use.SourceNamespace, use.Used);
            if (decision.Kind is not UseDecisionKind.Allowed)
            {
                string sourceDisplay = string.IsNullOrEmpty(use.SourceNamespace) ? "<global>" : use.SourceNamespace;
                failures.Add($"use {sourceDisplay} -> {DisplayTarget(use.Used)} is not allowed ({decision.Kind})");
                if (failures.Count >= 20)
                {
                    return failures;
                }
            }
        }

        IReadOnlyList<string> metricFailures = await CheckMetricsAsync(loaded, draft, repositoryRoot, cancellationToken).ConfigureAwait(false);
        failures.AddRange(metricFailures);

        // 0003 R-070: normal-mode init does exactly what it did before the
        // analyzer pass existed, so the DependencyAnalyzer self-check runs in
        // profile mode only.
        if (profileMode)
        {
            IReadOnlyList<string> analyzerFailures = await CheckAnalyzerAsync(loaded, yaml, profileMode, cancellationToken).ConfigureAwait(false);
            failures.AddRange(analyzerFailures);
        }

        return failures;
    }

    // R-050a / R-052: the DependencyAnalyzer is run on each loaded project's
    // compilation. The analyzer's options provider carries the profile-mode
    // signal, so the analyzer's profile-mode cycle rule applies and the cycle
    // edges the drafter recorded as debt do not produce SYA0003. Only profile
    // mode reaches this pass (0003 R-070). The YAML the drafter would write is
    // passed as the AdditionalFile the analyzer
    // recognises by name (ArchitectureManifestAnalyzer's contract).
    private static async Task<IReadOnlyList<string>> CheckAnalyzerAsync(
        LoadedSolution loaded,
        string manifestYaml,
        bool profileMode,
        CancellationToken cancellationToken)
    {
        List<string> failures = [];

        foreach (LoadedProject project in loaded.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AnalyzerConfigOptionsProvider provider = ProfileModeOptionsProvider.Wrap(
                HandWrittenCode.GetProvider(loaded, project),
                profileMode);
            ImmutableArray<AdditionalText> additional = [new ManifestText("/draft/architecture.yaml", manifestYaml)];
            CompilationWithAnalyzers withAnalyzers = project.Compilation.WithAnalyzers(
                [new DependencyAnalyzer(), new ArchitectureManifestAnalyzer()],
                new AnalyzerOptions(additional, provider));
            ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
            foreach (Diagnostic diagnostic in diagnostics)
            {
                string id = diagnostic.Id;
                if (id is "AD0001" or "CS8032" or "CS9057" or "SYA0001" or "SYA0002" or "SYA0003" or "SYA0004" or "SYA0901")
                {
                    failures.Add($"{project.AssemblyName}: {id}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}");
                }

                if (failures.Count >= 20)
                {
                    return failures;
                }
            }
        }

        return failures;
    }

    private static Task<IReadOnlyList<string>> CheckMetricsAsync(LoadedSolution loaded, InitDraft draft, string? repositoryRoot, CancellationToken cancellationToken)
    {
        List<string> failures = [];
        // The boundary scope of the run, created once.
        // The depth of inheritance stops at the first base from outside the
        // repository, the rule the analyzer applies.
        // Without a repository root the boundary is unknown and every base is
        // walked, as before the boundary existed.
        RepositoryBoundaryScope? boundary = RepositoryBoundaryScope.For(repositoryRoot);
        Dictionary<string, List<MetricDebtEntry>> byProject = [with(StringComparer.Ordinal)];
        foreach (MetricDebtDraftEntry entry in draft.MetricDebt)
        {
            if (!byProject.TryGetValue(entry.Project, out List<MetricDebtEntry>? list))
            {
                list = [];
                byProject[entry.Project] = list;
            }

            list.Add(new MetricDebtEntry(
                entry.Project,
                entry.Symbol,
                entry.CyclomaticComplexity,
                entry.MaintainabilityIndex,
                entry.ClassCoupling,
                entry.DepthOfInheritance,
                default));
        }

        foreach (LoadedProject project in loaded.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = byProject.TryGetValue(project.AssemblyName, out List<MetricDebtEntry>? entries);
            AnalyzerConfigOptionsProvider? provider = HandWrittenCode.GetProvider(loaded, project);
            CodeMetricData root = RepositoryBoundaryScope.Measure(boundary, project.Compilation, cancellationToken);
            ImmutableArray<MetricFinding> findings = MetricEvaluator.Evaluate(root, entries ?? []);

            // Mirrors the analyzer's generated-code filter (case 0003 R-050):
            // findings whose symbol is fully generated would not be reported
            // by the analyzer driver, so they must not block `init` here
            // either. Debt-entry findings (null symbol) are still failures.
            foreach (MetricFinding finding in findings)
            {
                if (finding.Symbol is not null && !HandWrittenCode.HasLocation(finding.Symbol, provider, cancellationToken))
                {
                    continue;
                }

                string symbolName = finding.Symbol?.ToDisplayString() ?? finding.Entry?.Symbol ?? "?";
                failures.Add($"metric finding in {project.AssemblyName} for {symbolName} ({finding.Key}, kind {finding.Kind})");
                if (failures.Count >= 20)
                {
                    return Task.FromResult<IReadOnlyList<string>>(failures);
                }
            }
        }

        return Task.FromResult<IReadOnlyList<string>>(failures);
    }

    private static string DisplayTarget(UsedSymbol used)
    {
        string targetNs = string.IsNullOrEmpty(used.TargetNamespace) ? "<global>" : used.TargetNamespace;
        return $"{targetNs} {used.DocumentationId}";
    }

    private sealed class ManifestText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText? GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}