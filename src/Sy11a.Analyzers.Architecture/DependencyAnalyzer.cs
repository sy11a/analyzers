using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Analyzers.Architecture;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DependencyAnalyzer : DiagnosticAnalyzer
{
    private const string Sy11aProfileModeOption = "build_property.Sy11aProfileMode";

    internal static readonly DiagnosticDescriptor UseNotAllowedRule = new(
        id: "SYA0001",
        title: "A use that no architecture rule allows",
        messageFormat: "{0}. Fix: move the code so the use goes through a namespace the rules allow, or invert it through an interface; change architecture.yaml only when the dependency is intended.",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A dependency that no rule allows is how layers erode: each one looks harmless, and together they tie the domain to infrastructure.",
        helpLinkUri: ArchitectureDescriptors.HelpLink);

    internal static readonly DiagnosticDescriptor DeniedApiRule = new(
        id: "SYA0002",
        title: "A use of a denied API",
        messageFormat: "{0}. Fix: take the capability from outside the layer (a constructor parameter or an interface the layer owns) instead of calling the denied API.",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A deny entry names an API the layer must never use, even where a broader allow would let it through, such as threads or non-deterministic IDs in the domain.",
        helpLinkUri: ArchitectureDescriptors.HelpLink);

    internal static readonly DiagnosticDescriptor NamespaceCycleRule = new(
        id: "SYA0003",
        title: "A namespace cycle",
        messageFormat: "namespace cycle: {0}. Fix: break the cycle by moving the shared type into a lower namespace both may use, or by inverting one edge through an interface owned by the lower side.",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Namespaces in a cycle can only be understood, tested and moved together, so the layer structure no longer means anything for them.",
        helpLinkUri: ArchitectureDescriptors.HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor StaleDebtRule = new(
        id: "SYA0004",
        title: "A debt edge that no longer occurs",
        messageFormat: "the debt edge '{0}' → '{1}' no longer occurs in this project. Fix: remove the debt edge from architecture.yaml.",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A debt edge that no longer occurs still permits the dependency, so it could quietly come back.",
        helpLinkUri: ArchitectureDescriptors.HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [UseNotAllowedRule, DeniedApiRule, NamespaceCycleRule, StaleDebtRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        ArchitectureAnalysis.RegisterGated(context, static (startContext, manifest) =>
        {
            RuleEngine engine = new(manifest);
            UseCollector collector = new();
            SourceText manifestText = ArchitectureAnalysis.ManifestTextOf(startContext.Options.AdditionalFiles, manifest.Path, startContext.CancellationToken);
            bool profileMode = IsProfileMode(startContext.Options.AnalyzerConfigOptionsProvider.GlobalOptions);

            startContext.RegisterSymbolAction(
                symbolContext => collector.AddSourceNamespace(UseWalker.NamespaceOf(symbolContext.Symbol)),
                SymbolKind.NamedType);
            startContext.RegisterSyntaxNodeAction(nodeContext => AnalyzeUse(nodeContext, engine, collector, profileMode), SyntaxKind.IdentifierName);
            startContext.RegisterSyntaxNodeAction(nodeContext => AnalyzeUse(nodeContext, engine, collector, profileMode), SyntaxKind.GenericName);
            startContext.RegisterSyntaxNodeAction(nodeContext => AnalyzeUse(nodeContext, engine, collector, profileMode), SyntaxKind.PredefinedType);
            startContext.RegisterCompilationEndAction(endContext => AnalyzeCompilationEnd(endContext, engine, collector, manifest, manifestText));
        });
    }

    private static void AnalyzeCompilationEnd(CompilationAnalysisContext context, RuleEngine engine, UseCollector collector, ArchitectureManifest manifest, SourceText manifestText)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        ImmutableArray<string> sourceNamespaces = collector.SourceNamespaces;
        bool profileMode = IsProfileMode(context.Options.AnalyzerConfigOptionsProvider.GlobalOptions);

        foreach ((ImmutableArray<string> namespaces, Location location) in CycleDetector.Find(collector.EdgeUses, sourceNamespaces))
        {
            // Case 0006 R-052 (profile mode only): a cycle is not reported
            // when every internal edge is covered by debt. An edge is
            // covered when every recorded use of it is debt-only
            // (`UseDecision.IsDebtOnly`, the same notion the arch tool's
            // SYA0005 uses), so a deny or a non-debt allow on any use keeps
            // the edge uncovered. Normal mode keeps the SYA0003 error for
            // every cycle: debt is not a way to record a namespace cycle
            // (0003 R-070, operator 2026-10-12).
            if (profileMode && namespaces.Length > 1 && CycleIsFullyCoveredByDebt(collector, namespaces))
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                NamespaceCycleRule,
                location,
                string.Join(" → ", namespaces) + " → " + namespaces[0]));
        }

        HashSet<RuleTarget> hitDebtTargets = [.. engine.HitDebtTargets];
        foreach (ManifestRule rule in manifest.Rules)
        {
            if (!rule.Debt || !engine.FromMatchesAnyNamespace(rule.From, sourceNamespaces))
            {
                continue;
            }

            foreach (RuleTarget target in rule.To)
            {
                if (hitDebtTargets.Contains(target))
                {
                    continue;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    StaleDebtRule,
                    ArchitectureAnalysis.LocationOf(manifest.Path, manifestText, target.Span),
                    rule.From,
                    target.TargetAsWritten()));
            }
        }
    }

    // Every internal edge of the strongly connected component (both
    // endpoints are members) is covered by debt: every recorded use of the
    // edge got a debt-only decision (`UseCollector.IsEdgeDebtOnly`). An edge
    // whose two namespaces lie in the same SCC is by definition an internal
    // edge, so the walk over the collector's edges is the simplest check.
    // Empty when the SCC has a single namespace (defensive — the detector
    // filters those, but the contract is small).
    private static bool CycleIsFullyCoveredByDebt(UseCollector collector, ImmutableArray<string> component)
    {
        HashSet<string> members = new(component, StringComparer.Ordinal);
        foreach (EdgeUse edge in collector.EdgeUses)
        {
            if (!members.Contains(edge.From) || !members.Contains(edge.To))
            {
                continue;
            }

            if (!collector.IsEdgeDebtOnly(edge.From, edge.To))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsProfileMode(AnalyzerConfigOptions globalOptions)
    {
        return globalOptions.TryGetValue(Sy11aProfileModeOption, out string? value)
            && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static void AnalyzeUse(SyntaxNodeAnalysisContext context, RuleEngine engine, UseCollector collector, bool profileMode)
    {
        if (!UseWalker.TryGetUse(context.Node, context.SemanticModel, context.CancellationToken, out Use? use))
        {
            return;
        }

        Use useValue = use!;
        UseDecision decision = profileMode
            ? engine.Decide(useValue.SourceNamespace, useValue.Used, reportDebtOnly: true)
            : engine.Decide(useValue.SourceNamespace, useValue.Used);
        collector.AddEdge(useValue.SourceNamespace, useValue.Used.TargetNamespace, useValue.Location, decision.IsDebtOnly);
        switch (decision.Kind)
        {
            case UseDecisionKind.Denied:
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DeniedApiRule,
                        useValue.Location,
                        UseMessages.Denied(useValue, decision)));
                    break;
                }

            case UseDecisionKind.NotAllowed:
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        UseNotAllowedRule,
                        useValue.Location,
                        UseMessages.NotAllowed(useValue, decision)));
                    break;
                }
        }
    }
}
