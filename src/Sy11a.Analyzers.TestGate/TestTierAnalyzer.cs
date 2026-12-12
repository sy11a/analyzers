using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.TestGate;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TestTierAnalyzer : DiagnosticAnalyzer
{
    private const string HelpLink = "https://github.com/sy11a/sy11a_analyzers/blob/master/docs/cases/0002-test-gate/spec.md";

    private static readonly string[] _tiers = ["small", "medium", "large"];

    private static readonly DiagnosticDescriptor _noValidTierRule = new(
        id: "SYT0001",
        title: "Test project declares no valid test tier",
        messageFormat: "Project '{0}' declares no valid Sy11aTestTier: found '{1}', expected small, medium or large. Fix: declare <Sy11aTestTier>small</Sy11aTestTier> (or medium or large) in the project file (R-020, R-027).",
        category: "Sy11a.Tests",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Without a valid declared tier, no tier's banned-symbol list applies, so a test can start processes, open sockets or read the clock unnoticed.",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor _referenceTierRule = new(
        id: "SYT0002",
        title: "Test project references test support of a higher or invalid tier",
        messageFormat: "Project '{0}' (Sy11aTestTier '{1}') references '{2}': {3}. Fix: raise this project's Sy11aTestTier to at least the referenced support's tier, or drop the reference; when the support's tier is invalid or conflicting, give it exactly one of small, medium or large (R-027).",
        category: "Sy11a.Tests",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A test that uses test support of a higher tier gets that tier's processes, network or clock, so its declared tier no longer holds.",
        helpLinkUri: HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private const string MetadataAttributeFullName = "System.Reflection.AssemblyMetadataAttribute";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [_noValidTierRule, _referenceTierRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(static analysisContext => AnalyzeCompilation(analysisContext));
    }

    private static void AnalyzeCompilation(CompilationAnalysisContext context)
    {
        AnalyzerConfigOptions globalOptions = context.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
        bool isTestProject = IsFlagOn(globalOptions, "build_property.IsTestProject")
            || IsFlagOn(globalOptions, "build_property.IsTestingPlatformApplication");
        _ = globalOptions.TryGetValue("build_property.Sy11aTestTier", out string? tier);

        if (tier is null || !TryGetTierRank(tier, out int ownRank))
        {
            if (isTestProject || tier is { Length: > 0 })
            {
                context.ReportDiagnostic(Diagnostic.Create(_noValidTierRule, Location.None, context.Compilation.Assembly.Name, tier ?? string.Empty));
            }

            return;
        }

        INamedTypeSymbol? metadataAttribute = context.Compilation.GetTypeByMetadataName(MetadataAttributeFullName);
        if (metadataAttribute is null)
        {
            // Fail closed (R-027): with a core library that lacks AssemblyMetadataAttribute
            // the tier of every reference is unreadable, and returning quietly would let a
            // higher-tier test support through. Report once for this compilation, naming
            // why the checks could not run, instead of skipping them.
            context.ReportDiagnostic(Diagnostic.Create(_referenceTierRule, Location.None,
                context.Compilation.Assembly.Name, tier, "the compilation",
                "tier checks could not run because System.Reflection.AssemblyMetadataAttribute could not be resolved"));
            return;
        }

        foreach (MetadataReference reference in context.Compilation.References)
        {
            if (context.Compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol referencedAssembly)
            {
                continue;
            }

            // Every Sy11aTestTier value counts: AssemblyMetadataAttribute is repeatable
            // and a test-support project can add its own copy in source before the
            // generated stamp, so the first value found is not necessarily the tier the
            // build stamped. The highest valid tier wins; an invalid or conflicting
            // value fails closed (R-027) instead of being skipped. The attribute class
            // is matched by its full metadata name, not symbol identity: a reference's
            // AssemblyMetadataAttribute can come from a different assembly identity
            // (e.g. a source-generated copy) and identity alone would skip it silently.
            List<string> referencedTiers = GetTierMetadataValues(referencedAssembly);
            if (referencedTiers.Count is 0)
            {
                continue;
            }

            string? problem = GetReferenceTierProblem(referencedTiers, out int referencedRank);
            if (problem is not null || referencedRank > ownRank)
            {
                context.ReportDiagnostic(Diagnostic.Create(_referenceTierRule, Location.None,
                    context.Compilation.Assembly.Name, tier, referencedAssembly.Name,
                    problem ?? $"Sy11aTestTier '{_tiers[referencedRank]}' is a higher tier"));
            }
        }
    }

    private static bool IsFlagOn(AnalyzerConfigOptions options, string key)
    {
        return options.TryGetValue(key, out string? value)
            && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetTierRank(string tier, out int rank)
    {
        rank = Array.IndexOf(_tiers, tier);
        return rank >= 0;
    }

    private static List<string> GetTierMetadataValues(IAssemblySymbol assembly)
    {
        List<string> values = [];
        foreach (AttributeData attribute in assembly.GetAttributes())
        {
            if (attribute.AttributeClass is not { } attributeClass
                || !string.Equals(FullMetadataName(attributeClass), MetadataAttributeFullName, StringComparison.Ordinal)
                || attribute.ConstructorArguments.Length is not 2
                || attribute.ConstructorArguments[0].Value is not string key
                || key is not "Sy11aTestTier"
                || attribute.ConstructorArguments[1].Value is not string value)
            {
                continue;
            }

            values.Add(value);
        }

        return values;
    }

    // The namespace-qualified metadata name of `type`, e.g.
    // "System.Reflection.AssemblyMetadataAttribute". Built from the containing
    // namespaces instead of ToDisplayString so the format stays under our control.
    private static string FullMetadataName(INamedTypeSymbol type)
    {
        string name = type.MetadataName;
        for (INamespaceSymbol? ns = type.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
        {
            name = ns.MetadataName + "." + name;
        }

        return name;
    }

    // For a non-empty list of Sy11aTestTier values: returns null when every value is
    // one of the three tiers, with the highest rank in `highestRank`; otherwise returns
    // the SYT0002 reason - any invalid value, or values that name different tiers.
    private static string? GetReferenceTierProblem(List<string> values, out int highestRank)
    {
        highestRank = -1;
        bool conflict = false;
        string? invalid = null;
        foreach (string value in values)
        {
            if (!TryGetTierRank(value, out int rank))
            {
                invalid ??= value;
                continue;
            }

            if (highestRank >= 0 && rank != highestRank)
            {
                conflict = true;
            }

            if (rank > highestRank)
            {
                highestRank = rank;
            }
        }

        if (invalid is not null)
        {
            return $"Sy11aTestTier '{invalid}' is not one of small, medium or large";
        }

        return conflict
            ? $"Sy11aTestTier metadata conflicts: '{string.Join("', '", values)}'"
            : null;
    }
}
