using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Runs the dependency analyzer (SYA0001-SYA0004) and the manifest analyzer on an in-memory compilation: the manifest is an
/// <c>AdditionalText</c>, the test-project properties are global analyzer options.
/// </summary>
internal static class DependencyHarness
{
    // The widget type the dependency tests use: a type in App.Infrastructure that the sources use.
    public const string Widget = """
        namespace App.Infrastructure
        {
            public class Widget { }
        }
        """;

    // The cancellation token of the running test.
    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// The run the dependency tests share: the manifest and the sources.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> RunAsync(string yaml, params (string Path, string Text)[] sources)
        => Findings(await Prepare(yaml, sources, Token).GetAnalyzerDiagnosticsAsync(Token));

    /// <summary>
    /// The same run in a console application, for the top-level statements of the global-namespace tests.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> RunConsoleAsync(string yaml, params (string Path, string Text)[] sources)
        => Findings(await Prepare(yaml, sources, Token, outputKind: OutputKind.ConsoleApplication).GetAnalyzerDiagnosticsAsync(Token));

    /// <summary>
    /// The SYA0001 case the dependency tests share: the widget type, a source that uses it, the manifest that decides and
    /// the message the manifest produces. The case's data is the manifest, the source, the file the source is in and the
    /// message; the shape around them is one.
    /// </summary>
    public static async Task<Diagnostic> AssertRefusedUseAsync(
        string yaml, string source, string path, string message, bool console = false)
    {
        (string Path, string Text)[] sources = [("/src/widget.cs", Widget), (path, source)];
        ImmutableArray<Diagnostic> found = console
            ? await RunConsoleAsync(yaml, sources)
            : await RunAsync(yaml, sources);

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0001", only.Id, StringComparer.Ordinal);
        Assert.Equal(message + FixClauses.Sya0001, ManifestHarness.MessageOf(only), StringComparer.Ordinal);
        return only;
    }

    public static async Task<ImmutableArray<Diagnostic>> RunAsync(
        string yaml,
        IEnumerable<(string Path, string Text)> sources,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? properties = null,
        IEnumerable<MetadataReference>? extraReferences = null,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary)
        => Findings(await Prepare(yaml, sources, cancellationToken, properties, extraReferences, outputKind).GetAnalyzerDiagnosticsAsync(cancellationToken));

    /// <summary>
    /// The dependency run before it starts: the sources compiled (and checked to compile) with the dependency analyzer and
    /// the manifest analyzer attached.
    /// </summary>
    public static CompilationWithAnalyzers Prepare(
        string yaml,
        IEnumerable<(string Path, string Text)> sources,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? properties = null,
        IEnumerable<MetadataReference>? extraReferences = null,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary)
    {
        CSharpCompilation compilation = Compile(sources, extraReferences, cancellationToken, outputKind);
        AssertCompiles(compilation, cancellationToken);
        return WithAnalyzers(compilation, new DependencyAnalyzer(), yaml, properties);
    }

    public static void AssertCompiles(Compilation compilation, CancellationToken cancellationToken)
    {
        Diagnostic[] errors = [.. compilation.GetDiagnostics(cancellationToken).Where(d => d.Severity is DiagnosticSeverity.Error)];
        Assert.True(errors.Length is 0, "the sample does not compile: " + string.Join("; ", errors.Select(d => d.ToString())));
    }

    /// <summary>
    /// <paramref name="compilation"/> with <paramref name="analyzer"/> and the manifest analyzer attached; <paramref name="yaml"/>
    /// is the manifest, or null for none.
    /// </summary>
    public static CompilationWithAnalyzers WithAnalyzers(
        Compilation compilation,
        DiagnosticAnalyzer analyzer,
        string? yaml,
        IReadOnlyDictionary<string, string>? properties)
    {
        ImmutableArray<AdditionalText> additional = yaml is null ? [] : [new ManifestFile(ManifestHarness.RepoManifestPath, yaml)];
        return compilation.WithAnalyzers(
            [analyzer, new ArchitectureManifestAnalyzer()],
            new AnalyzerOptions(additional, new FixedOptionsProvider(properties ?? new Dictionary<string, string>(StringComparer.Ordinal))));
    }

    /// <summary>
    /// The diagnostics of a finished run, after checking that no analyzer threw: Roslyn reports a thrown analyzer as an
    /// <c>AD0001</c> diagnostic among the findings, which a test that expects no finding would otherwise read as a pass.
    /// </summary>
    public static ImmutableArray<Diagnostic> Findings(ImmutableArray<Diagnostic> found)
    {
        Diagnostic? thrown = found.FirstOrDefault(d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        Assert.True(thrown is null, "an analyzer threw: " + thrown?.GetMessage(CultureInfo.InvariantCulture));
        return found;
    }

    public static CSharpCompilation Compile(
        IEnumerable<(string Path, string Text)> sources,
        IEnumerable<MetadataReference>? extraReferences,
        CancellationToken cancellationToken,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary)
    {
        List<MetadataReference> references = [ManifestHarness.CoreLibraryReference, ManifestHarness.SystemRuntimeReference];
        if (extraReferences is not null)
        {
            references.AddRange(extraReferences);
        }

        return CSharpCompilation.Create(
            "Sample",
            sources.Select(s => CSharpSyntaxTree.ParseText(s.Text, path: s.Path, cancellationToken: cancellationToken)),
            references,
            new CSharpCompilationOptions(outputKind));
    }

    public static string TextOf(Location location) => location.SourceTree!.ToString()[location.SourceSpan.Start..location.SourceSpan.End];

    public static Dictionary<string, string> Properties(string key, string value)
        => new(StringComparer.Ordinal) { [key] = value };

    internal sealed class FixedOptionsProvider(IReadOnlyDictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new FixedOptions(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class FixedOptions(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
        {
            if (values.TryGetValue(key, out string? found))
            {
                value = found;
                return true;
            }

            value = null;
            return false;
        }
    }
}
