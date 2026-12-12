using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// The in-process run shared by the suppressor tests (#653): a stand-in analyzer reports the finding a suppressor
/// judges, so the cases need no NetAnalyzers or Meziantou, and the run reads back which findings came back suppressed.
/// </summary>
internal static class SuppressorHarness
{
    /// <summary>
    /// Reports the given id on the name of every class, struct, interface and record declaration: the place where
    /// CA1515 and MA0182 report.
    /// </summary>
    private const string EveryTypeAnalyzerSource = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.CSharp.Syntax;
        using Microsoft.CodeAnalysis.Diagnostics;

        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class EveryTypeAnalyzer : DiagnosticAnalyzer
        {
            private readonly DiagnosticDescriptor _rule;

            public EveryTypeAnalyzer(string id) => _rule = new DiagnosticDescriptor(id, "Type", "Type {0}", "Test", DiagnosticSeverity.Warning, true);

            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(_rule);

            public override void Initialize(AnalysisContext context)
            {
                context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
                context.EnableConcurrentExecution();
                context.RegisterSyntaxNodeAction(
                    c =>
                    {
                        SyntaxToken name = ((TypeDeclarationSyntax)c.Node).Identifier;
                        c.ReportDiagnostic(Diagnostic.Create(_rule, name.GetLocation(), name.ValueText));
                    },
                    SyntaxKind.ClassDeclaration,
                    SyntaxKind.StructDeclaration,
                    SyntaxKind.InterfaceDeclaration,
                    SyntaxKind.RecordDeclaration,
                    SyntaxKind.RecordStructDeclaration);
            }
        }
        """;

    private static readonly Type _everyTypeAnalyzer = StandInCompilation.LoadAnalyzerType(EveryTypeAnalyzerSource, "EveryTypeAnalyzer");

    /// <summary>
    /// A stand-in analyzer that reports <paramref name="id"/> on the name of every type declaration.
    /// </summary>
    public static DiagnosticAnalyzer EveryTypeAnalyzer(string id) => (DiagnosticAnalyzer)Activator.CreateInstance(_everyTypeAnalyzer, id)!;

    /// <summary>
    /// Runs <paramref name="standIn"/> and <paramref name="suppressor"/> over <paramref name="compilation"/>, with the
    /// suppressed findings reported too.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> RunAsync(Compilation compilation, DiagnosticAnalyzer standIn, DiagnosticSuppressor suppressor)
    {
        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            [standIn, suppressor],
            new CompilationWithAnalyzersOptions(
                new AnalyzerOptions([]),
                onAnalyzerException: null,
                concurrentAnalysis: false,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: true));
        ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        // an analyzer or suppressor that threw comes back as AD0001: fail the run on it, not later on a missing finding
        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        return diagnostics;
    }

    /// <summary>
    /// Per source text of a finding's span, whether the finding there came back suppressed; every finding must carry
    /// <paramref name="reportedId"/>. Findings that share a text (two stand-in types of one name) must agree, so a
    /// wrongly suppressed finding cannot hide behind a kept one of the same name.
    /// </summary>
    public static Dictionary<string, bool> SuppressedBySpan(ImmutableArray<Diagnostic> diagnostics, string reportedId)
    {
        Assert.All(diagnostics, d => Assert.Equal(reportedId, d.Id));
        Dictionary<string, bool> bySpan = [with(StringComparer.Ordinal)];
        foreach (Diagnostic diagnostic in diagnostics)
        {
            string text = diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan);
            if (bySpan.TryGetValue(text, out bool seen))
            {
                Assert.True(seen == diagnostic.IsSuppressed, $"two findings on {text} disagree on suppression");
                continue;
            }

            bySpan[text] = diagnostic.IsSuppressed;
        }

        return bySpan;
    }

    /// <summary>
    /// Runs the every-type stand-in for <paramref name="reportedId"/> with <paramref name="suppressor"/> over
    /// <paramref name="source"/> and reads back, per declared type name, whether its finding came back suppressed.
    /// </summary>
    public static async Task<Dictionary<string, bool>> SuppressedByTypeAsync(
        DiagnosticSuppressor suppressor,
        string source,
        IEnumerable<MetadataReference> references,
        string reportedId)
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(source, references), EveryTypeAnalyzer(reportedId), suppressor);
        return SuppressedBySpan(diagnostics, reportedId);
    }

    /// <summary>
    /// Asserts, per declared type name of <paramref name="byType"/>, which findings came back suppressed and which did not.
    /// </summary>
    public static void AssertTypeSuppression(Dictionary<string, bool> byType, string caseName, string[] suppressed, string[] notSuppressed)
    {
        Assert.All(suppressed, type => Assert.True(byType[type], $"{caseName}: {type} should be suppressed"));
        Assert.All(notSuppressed, type => Assert.False(byType[type], $"{caseName}: {type} should not be suppressed"));
    }

    /// <summary>
    /// The type names of a comma-separated list; an empty text is no name.
    /// </summary>
    public static string[] Names(string commaSeparated) => commaSeparated.Split(',', StringSplitOptions.RemoveEmptyEntries);
}

