using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Metrics;

namespace Sy11a.Analyzers.Architecture;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MetricAnalyzer : DiagnosticAnalyzer
{
    internal static readonly DiagnosticDescriptor CyclomaticComplexityRule = new(
        id: "SYA0101",
        title: "Cyclomatic complexity over the threshold",
        messageFormat: MetricMessages.CyclomaticComplexityFormat,
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A method with many paths through it is hard to read and needs a test per path; past the limit, defects hide in the paths nobody tests.",
        helpLinkUri: ArchitectureDescriptors.HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor MaintainabilityIndexRule = new(
        id: "SYA0102",
        title: "Maintainability index under the threshold",
        messageFormat: MetricMessages.MaintainabilityIndexFormat,
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A low maintainability index (long, complex code with many operators and operands) predicts code that is expensive to change safely.",
        helpLinkUri: ArchitectureDescriptors.HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor ClassCouplingRule = new(
        id: "SYA0103",
        title: "Class coupling over the threshold",
        messageFormat: MetricMessages.ClassCouplingFormat,
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A type or member that uses very many other types breaks whenever any of them changes, and it is hard to test in isolation.",
        helpLinkUri: ArchitectureDescriptors.HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor DepthOfInheritanceRule = new(
        id: "SYA0104",
        title: "Depth of inheritance over the threshold",
        messageFormat: MetricMessages.DepthOfInheritanceFormat,
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A deep inheritance chain spreads one type's behaviour over many base classes; a change to any base affects everything below it.",
        helpLinkUri: ArchitectureDescriptors.HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor DebtTooHighRule = new(
        id: "SYA0105",
        title: "A metric above its recorded debt",
        messageFormat: "'{0}' has a {1} of {2}, worse than the debt of {3} recorded in architecture.yaml. Fix: bring the symbol back to its recorded value or lower.",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Recorded metric debt is a ceiling, not a licence: a symbol that gets worse than its debt entry adds new debt nobody approved.",
        helpLinkUri: ArchitectureDescriptors.HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor DebtStaleRule = new(
        id: "SYA0106",
        title: "A metric debt entry that is stale or too high",
        messageFormat: "the {1} debt of '{0}' in architecture.yaml {2}. Fix: when the value is now within the limit, or the symbol or metric is gone, remove the entry; when it is only lower, set the entry to the current value.",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A debt entry for a symbol that improved, disappeared or no longer has the metric keeps a ceiling higher than needed, so the symbol could get worse again unnoticed.",
        helpLinkUri: ArchitectureDescriptors.HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    // The notes say what is wrong; the fix sentence in the descriptor
    // says what to change, so no note carries an instruction of its own.
    private const string GoneNote = "is stale: the symbol no longer exists";

    private const string NotApplicableNote = "is stale: the metric does not apply to this symbol";

    // The MSBuild property that names the assemblies the project references
    // contributed (#686), as the build computed them.
    private const string ProjectReferenceAssembliesOption = "build_property.Sy11aProjectReferenceAssemblies";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
    {
        get
        {
            return
                [
                    CyclomaticComplexityRule,
                    MaintainabilityIndexRule,
                    ClassCouplingRule,
                    DepthOfInheritanceRule,
                    DebtTooHighRule,
                    DebtStaleRule,
                ];
        }
    }

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(static compilationContext =>
        {
            compilationContext.CancellationToken.ThrowIfCancellationRequested();
            ArchitectureAnalysisResult gate = ArchitectureAnalysis.Get(compilationContext.Compilation, compilationContext.Options.AdditionalFiles, compilationContext.CancellationToken);
            if (gate.Manifest is not { } manifest)
            {
                return;
            }

            string repositoryRoot = RepositoryBoundary.RootFromManifestPath(manifest.Path);
            CodeMetricData root = CodeMetricData.Compute(new MetricsContext(
                compilationContext.Compilation,
                compilationContext.CancellationToken,
                isOutsideRepository: RepositoryBoundary.IsOutside(
                    compilationContext.Compilation,
                    repositoryRoot,
                    projectReferencePaths: ProjectReferencePaths(compilationContext.Options))));
            SourceText manifestText = ArchitectureAnalysis.ManifestTextOf(compilationContext.Options.AdditionalFiles, manifest.Path, compilationContext.CancellationToken);
            ImmutableArray<MetricFinding> findings = MetricEvaluator.Evaluate(
                root,
                manifest.MetricDebt.Where(e => string.Equals(e.Project, compilationContext.Compilation.AssemblyName, StringComparison.Ordinal)));

            foreach (MetricFinding finding in findings)
            {
                Report(compilationContext, finding, manifest, manifestText);
            }
        });
    }

    // The paths of the assemblies the project references contributed, as the
    // MSBuild property `Sy11aProjectReferenceAssemblies` spells them (#686).
    // A reference whose path is in the set is inside the repository even when
    // it was built outside it, so the depth of inheritance counts through it
    // instead of stopping there. The property is absent when the build did
    // not compute it (a project that does not import the package's props),
    // and the result is then null: today's behaviour is kept, so a project
    // reference built outside the repository counts as outside, the depth walk
    // stops there and the depth can be under-counted. That is fail-open for
    // SYA0104, as before the property existed.
    private static IReadOnlyCollection<string>? ProjectReferencePaths(AnalyzerOptions options)
    {
        if (!options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(ProjectReferenceAssembliesOption, out string? value))
        {
            return null;
        }

        return RepositoryBoundary.ParseProjectReferencePaths(value);
    }

    private static void Report(CompilationAnalysisContext context, MetricFinding finding, ArchitectureManifest manifest, SourceText manifestText)
    {
        switch (finding.Kind)
        {
            case MetricFindingKind.OverThreshold:
                {
                    ReportOverThreshold(context, finding);
                    break;
                }

            case MetricFindingKind.WorseThanDebt:
                {
                    ReportWorseThanDebt(context, finding);
                    break;
                }

            case MetricFindingKind.DebtTooHigh:
                {
                    ReportStale(context, finding, manifest, manifestText, TooHighNote(finding.Value));
                    break;
                }

            case MetricFindingKind.DebtWithinThreshold:
                {
                    ReportStale(context, finding, manifest, manifestText, StaleValueNote(finding.Value, finding.Threshold));
                    break;
                }

            case MetricFindingKind.DebtSymbolGone:
                {
                    ReportStale(context, finding, manifest, manifestText, GoneNote);
                    break;
                }

            case MetricFindingKind.DebtNotApplicable:
                {
                    ReportStale(context, finding, manifest, manifestText, NotApplicableNote);
                    break;
                }
        }
    }

    // The shared guards of the two symbol-backed reports: a finding
    // without a symbol, or whose symbol has no source location, is
    // dropped.
    private static (ISymbol Symbol, Location Location)? SourceSymbolLocation(MetricFinding finding)
    {
        if (finding.Symbol is not { } symbol)
        {
            return null;
        }

        if (FirstSourceLocation(symbol) is not { } location)
        {
            return null;
        }

        return (symbol, location);
    }

    private static void ReportOverThreshold(CompilationAnalysisContext context, MetricFinding finding)
    {
        if (SourceSymbolLocation(finding) is not (ISymbol symbol, Location location))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            DescriptorFor(finding.Key),
            location,
            symbol.ToDisplayString(),
            finding.Value,
            finding.Threshold));
    }

    private static void ReportWorseThanDebt(CompilationAnalysisContext context, MetricFinding finding)
    {
        if (SourceSymbolLocation(finding) is not (ISymbol symbol, Location location))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            DebtTooHighRule,
            location,
            symbol.ToDisplayString(),
            finding.Key,
            finding.Value,
            finding.Debt));
    }

    private static void ReportStale(CompilationAnalysisContext context, MetricFinding finding, ArchitectureManifest manifest, SourceText manifestText, string note)
    {
        context.ReportDiagnostic(Diagnostic.Create(
            DebtStaleRule,
            ArchitectureAnalysis.LocationOf(manifest.Path, manifestText, finding.Entry!.Span),
            finding.Entry!.Symbol,
            finding.Key,
            note));
    }

    private static DiagnosticDescriptor DescriptorFor(string key)
    {
        return key switch
        {
            "cyclomatic_complexity" => CyclomaticComplexityRule,
            "maintainability_index" => MaintainabilityIndexRule,
            "class_coupling" => ClassCouplingRule,
            _ => DepthOfInheritanceRule,
        };
    }

    private static Location? FirstSourceLocation(ISymbol symbol)
    {
        foreach (Location candidate in symbol.Locations)
        {
            if (candidate.IsInSource)
            {
                return candidate;
            }
        }

        return null;
    }

    private static string StaleValueNote(int value, int threshold) =>
        string.Format(CultureInfo.InvariantCulture, "is stale: the value is now {0}, within the limit of {1}", value, threshold);

    private static string TooHighNote(int value) =>
        string.Format(CultureInfo.InvariantCulture, "is too high: the value is now {0}", value);
}
