using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Runs the manifest analyzer on a small compilation with the given additional files, without a build.
/// </summary>
internal static class ManifestHarness
{
    public const string RepoManifestPath = "/repo/architecture.yaml";

    // Created once per process: Roslyn reads each file into native memory that only a finalizer frees, so a reference per
    // compilation grows the test host by gigabytes. A MetadataReference is immutable and safe to share.
    public static readonly MetadataReference CoreLibraryReference = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);

    public static readonly MetadataReference SystemRuntimeReference = MetadataReference.CreateFromFile(
        Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll"));

    public static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";

    public static CSharpCompilation CreateCompilation()
    {
        MetadataReference[] references = [CoreLibraryReference, SystemRuntimeReference];

        return CSharpCompilation.Create(
            "Sample",
            [CSharpSyntaxTree.ParseText("public class Sample { }", cancellationToken: TestContext.Current.CancellationToken)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    public static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(CancellationToken cancellationToken, params ManifestFile[] files)
        => DependencyHarness.Findings(await WithManifests(files).GetAnalyzerDiagnosticsAsync(cancellationToken));

    public static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string yaml, CancellationToken cancellationToken)
        => DependencyHarness.Findings(await WithManifests(new ManifestFile(RepoManifestPath, yaml)).GetAnalyzerDiagnosticsAsync(cancellationToken));

    // The sample compilation with the manifest analyzer attached and the files as its additional texts.
    private static CompilationWithAnalyzers WithManifests(params ManifestFile[] files)
    {
        ImmutableArray<AdditionalText> additional = [.. files];
        return CreateCompilation().WithAnalyzers(
            [new Sy11a.Analyzers.Architecture.ArchitectureManifestAnalyzer()],
            new AnalyzerOptions(additional));
    }

    public static int LineOf(Diagnostic diagnostic) => diagnostic.Location.GetLineSpan().StartLinePosition.Line;

    public static string MessageOf(Diagnostic diagnostic) => diagnostic.GetMessage(CultureInfo.InvariantCulture);

    /// <summary>
    /// An error located in architecture.yaml at the 0-based <paramref name="line"/>.
    /// </summary>
    public static void AssertManifestError(Diagnostic diagnostic, string id, string message, int line)
    {
        Assert.Equal(id, diagnostic.Id, StringComparer.Ordinal);
        Assert.Equal(message, MessageOf(diagnostic), StringComparer.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(RepoManifestPath, diagnostic.Location.GetLineSpan().Path, StringComparer.Ordinal);
        Assert.Equal(line, LineOf(diagnostic));
    }

    public static string Describe(Diagnostic diagnostic) => string.Create(CultureInfo.InvariantCulture, $"{LineOf(diagnostic)}|{MessageOf(diagnostic)}");
}
