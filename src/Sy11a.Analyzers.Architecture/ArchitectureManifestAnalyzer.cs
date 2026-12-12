using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.Architecture;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ArchitectureManifestAnalyzer : DiagnosticAnalyzer
{
    public const string ManifestFileName = "architecture.yaml";

    internal static readonly DiagnosticDescriptor ManifestRule = new(
        id: "SYA0901",
        title: "The architecture manifest is missing or invalid",
        messageFormat: "{0}. Fix: correct architecture.yaml so it parses and every name in it is defined, keep exactly one architecture.yaml above the project, or create it with `sy11a-arch init`.",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Without a valid architecture.yaml above the project, no dependency or metric rule can run, so the architecture is not checked at all.",
        helpLinkUri: ArchitectureDescriptors.HelpLink,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [ManifestRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(static context =>
        {
            ArchitectureAnalysisResult result = ArchitectureAnalysis.Get(context.Compilation, context.Options.AdditionalFiles, context.CancellationToken);
            foreach (Diagnostic diagnostic in result.Diagnostics)
            {
                context.ReportDiagnostic(diagnostic);
            }
        });
    }
}
