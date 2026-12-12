using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Sy11a.Catalog.Analysis;

namespace Sy11a.Catalog.SmallTests;

public sealed class AnalyzerReaderTests : IDisposable
{
    private const string Usings = """
        using System;
        using System.Collections.Immutable;
        using System.Composition;
        using System.Threading.Tasks;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CodeFixes;
        using Microsoft.CodeAnalysis.Diagnostics;

        """;

    private static readonly Lazy<MetadataReference[]> _references = new(() =>
    {
        string trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return
        [
            .. trusted
            .Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is { } name
                && (name.StartsWith("System.", StringComparison.Ordinal)
                    || name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)
                    || name is "mscorlib.dll" or "netstandard.dll"))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)),
        ];
    });

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Compile(string assemblyName, string source)
    {
        CSharpCompilation compilation = CreateCompilation(assemblyName, source);

        string directory = _temp.Combine(assemblyName);
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, assemblyName + ".dll");
        EmitResult result = compilation.Emit(path, cancellationToken: TestContext.Current.CancellationToken);
        AssertEmitted(result);
        return path;
    }

    private static CSharpCompilation CreateCompilation(string assemblyName, string source)
    {
        return CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(Usings + source, cancellationToken: TestContext.Current.CancellationToken)],
            _references.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static void AssertEmitted(EmitResult result)
    {
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error)));
    }

    private static string Analyzer(string typeName, string languages, string modifiers, string ids, string constructorBody = "")
    {
        string descriptors = string.Join(
            ", ",
            ids.Split(',').Select(id =>
                $"new DiagnosticDescriptor(\"{id}\", \"Title {id}\", \"Message\", \"Cat\", DiagnosticSeverity.Warning, true)"));
        return $$"""
            [DiagnosticAnalyzer({{languages}})]
            public {{modifiers}} class {{typeName}} : DiagnosticAnalyzer
            {
                {{constructorBody}}
                public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create({{descriptors}});
                public override void Initialize(AnalysisContext context) { }
            }

            """;
    }

    private static string Fixer(string typeName, string ids, bool fixAll)
    {
        string idList = string.Join(", ", ids.Split(',').Select(id => $"\"{id}\""));
        string fixAllBody = fixAll ? "WellKnownFixAllProviders.BatchFixer" : "null!";
        return $$"""
            [ExportCodeFixProvider(LanguageNames.CSharp, Name = "{{typeName}}")]
            [Shared]
            public class {{typeName}} : CodeFixProvider
            {
                public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create({{idList}});
                public override FixAllProvider GetFixAllProvider() => {{fixAllBody}};
                public override Task RegisterCodeFixesAsync(CodeFixContext context) => Task.CompletedTask;
            }

            """;
    }

    [Fact]
    public void Reads_csharp_analyzer_with_two_descriptors()
    {
        string path = Compile("ReaderCSharp", Analyzer("TwoRules", "LanguageNames.CSharp", "sealed", "TST001,TST002"));

        LoadOutcome outcome = AnalyzerReader.Load(path, TestContext.Current.CancellationToken);

        AnalyzerInfo analyzer = Assert.Single(outcome.Analyzers);
        Assert.Equal("TwoRules", analyzer.TypeName);
        Assert.Equal(["TST001", "TST002"], analyzer.Descriptors.Select(d => d.Id), StringComparer.Ordinal);
        Assert.Empty(outcome.Warnings);
        Assert.Empty(outcome.SkippedTypeNames);
    }

    [Fact]
    public void Ignores_visual_basic_only_and_abstract_analyzers()
    {
        string path = Compile(
            "ReaderIgnored",
            Analyzer("BasicOnly", "LanguageNames.VisualBasic", "sealed", "TST010")
            + Analyzer("AbstractOne", "LanguageNames.CSharp", "abstract", "TST011")
            + Analyzer("Included", "LanguageNames.CSharp, LanguageNames.VisualBasic", "sealed", "TST012"));

        LoadOutcome outcome = AnalyzerReader.Load(path, TestContext.Current.CancellationToken);

        AnalyzerInfo analyzer = Assert.Single(outcome.Analyzers);
        Assert.Equal("Included", analyzer.TypeName);
        Assert.Empty(outcome.SkippedTypeNames);
    }

    [Fact]
    public void Throwing_constructor_gives_warning_and_skipped_type()
    {
        string path = Compile(
            "ReaderThrowing",
            Analyzer("Broken", "LanguageNames.CSharp", "sealed", "TST020", "public Broken() { throw new InvalidOperationException(\"boom\"); }")
            + Analyzer("Healthy", "LanguageNames.CSharp", "sealed", "TST021"));

        LoadOutcome outcome = AnalyzerReader.Load(path, TestContext.Current.CancellationToken);

        Assert.Equal(["Broken"], outcome.SkippedTypeNames);
        string warning = Assert.Single(outcome.Warnings);
        Assert.Contains("Broken", warning, StringComparison.Ordinal);
        AnalyzerInfo analyzer = Assert.Single(outcome.Analyzers);
        Assert.Equal("Healthy", analyzer.TypeName);
    }

    [Fact]
    public void Fixer_in_separate_assembly_reports_fixable_ids_and_fix_all()
    {
        // Meziantou and Roslynator ship analyzers and fixers in separate assemblies.
        string analyzerPath = Compile("ReaderSplitAnalyzers", Analyzer("Rules", "LanguageNames.CSharp", "sealed", "TST030,TST031"));
        string fixerPath = Compile(
            "ReaderSplitFixers",
            Fixer("WithFixAll", "TST030,TST031", fixAll: true) + Fixer("WithoutFixAll", "TST032", fixAll: false));

        LoadOutcome analyzerOutcome = AnalyzerReader.Load(analyzerPath, TestContext.Current.CancellationToken);
        LoadOutcome fixerOutcome = AnalyzerReader.Load(fixerPath, TestContext.Current.CancellationToken);

        _ = Assert.Single(analyzerOutcome.Analyzers);
        Assert.Empty(analyzerOutcome.CodeFixes);
        Assert.Empty(fixerOutcome.Analyzers);
        Assert.Empty(fixerOutcome.Warnings);

        CodeFixInfo withFixAll = Assert.Single(fixerOutcome.CodeFixes, f => f.TypeName is "WithFixAll");
        Assert.Equal(["TST030", "TST031"], withFixAll.FixableDiagnosticIds);
        Assert.True(withFixAll.FixAllProvider);

        CodeFixInfo withoutFixAll = Assert.Single(fixerOutcome.CodeFixes, f => f.TypeName is "WithoutFixAll");
        Assert.Equal(["TST032"], withoutFixAll.FixableDiagnosticIds);
        Assert.False(withoutFixAll.FixAllProvider);
    }

    [Fact]
    public void Ignores_visual_basic_only_fixer()
    {
        string path = Compile(
            "ReaderBasicFixer",
            Fixer("CSharpFixer", "TST040", fixAll: true).Replace("LanguageNames.CSharp, Name = \"CSharpFixer\"", "LanguageNames.VisualBasic, Name = \"CSharpFixer\"", StringComparison.Ordinal));

        LoadOutcome outcome = AnalyzerReader.Load(path, TestContext.Current.CancellationToken);

        Assert.Empty(outcome.CodeFixes);
    }
}
