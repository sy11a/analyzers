using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// Runs one test-gate analyzer in process over a source text, with the test-scope facts the package target computes written out
/// as fixed analyzer options. The source's first line is line 1: the usings are put on that same line.
/// </summary>
internal static class TestGateAnalyzerHarness
{
    private const string Usings = "using System; using System.Collections.Generic; using System.IO; using System.Threading; using System.Threading.Tasks; ";

    private static readonly MetadataReference[] _references = LoadReferences();

    public static Dictionary<string, string> TestProject() =>
        new(StringComparer.Ordinal) { ["build_property.IsTestProject"] = "true" };

    public static Dictionary<string, string> TestSupport() =>
        new(StringComparer.Ordinal) { ["build_property.Sy11aTestTier"] = "unit" };

    public static Dictionary<string, string> NotATestProject() => [with(StringComparer.Ordinal)];

    public static async Task<Finding[]> AnalyzeAsync(DiagnosticAnalyzer analyzer, string source, Dictionary<string, string> options)
    {
        ImmutableArray<Diagnostic> diagnostics = await WithOptions(Compile(source), analyzer, options).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        return [.. diagnostics.Select(d => ToFinding(d)).OrderBy(f => f.Line)];
    }

    /// <summary>
    /// <paramref name="compilation"/> with <paramref name="analyzer"/> attached and <paramref name="options"/> as the global analyzer options.
    /// </summary>
    public static CompilationWithAnalyzers WithOptions(Compilation compilation, DiagnosticAnalyzer analyzer, Dictionary<string, string> options) =>
        compilation.WithAnalyzers([analyzer], new AnalyzerOptions([], new FixedOptionsProvider(options)));

    /// <summary>
    /// The id and message of each of <paramref name="diagnostics"/>, in order.
    /// </summary>
    public static (string Id, string Message)[] IdsAndMessages(ImmutableArray<Diagnostic> diagnostics) =>
        [.. diagnostics.Select(d => (d.Id, d.GetMessage(CultureInfo.InvariantCulture))).Order()];

    /// <summary>
    /// Every assembly of this test process, the references <see cref="AnalyzeAsync"/> compiles against.
    /// </summary>
    public static IReadOnlyList<MetadataReference> PlatformReferences => _references;

    /// <summary>
    /// Only the core library and System.Runtime.
    /// </summary>
    public static MetadataReference[] CoreReferences()
    {
        string coreLibrary = typeof(object).Assembly.Location;
        string[] paths = [coreLibrary, Path.Combine(Path.GetDirectoryName(coreLibrary)!, "System.Runtime.dll")];
        return [.. paths.Select(path => MetadataReference.CreateFromFile(path))];
    }

    /// <summary>
    /// A library compilation of one source text that the test asserts has no compiler error.
    /// </summary>
    public static CSharpCompilation CompileWithoutErrors(string source, IEnumerable<MetadataReference> references)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Tests",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity is DiagnosticSeverity.Error));
        return compilation;
    }

    private static MetadataReference[] LoadReferences()
    {
        string platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return [.. platform.Split(Path.PathSeparator).Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))];
    }

    private static CSharpCompilation Compile(string source) => CompileWithoutErrors(Usings + source, _references);

    private static Finding ToFinding(Diagnostic diagnostic) =>
        new(diagnostic.Id, diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1, diagnostic.GetMessage(CultureInfo.InvariantCulture));

    internal sealed record Finding(string Id, int Line, string Message);

    internal sealed class FixedOptionsProvider(Dictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new FixedOptions(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class FixedOptions(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
