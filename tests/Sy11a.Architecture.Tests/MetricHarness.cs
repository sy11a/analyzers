using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Analyzers.Architecture;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Runs the metric analyzer (SYA0101-SYA0106) and the manifest analyzer on in-memory sources: the manifest is an
/// <c>AdditionalText</c> (or absent), the compilation is named <c>Sample</c>, so <c>project: Sample</c> is this compilation.
/// </summary>
internal static class MetricHarness
{
    public const string Project = "Sample";

    public const string NoDebt = "version: 1\nrules: []\n";

    public static async Task<ImmutableArray<Diagnostic>> RunAsync(
        string? yaml,
        IEnumerable<string> sources,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? properties = null)
    {
        CSharpCompilation compilation = Compile(sources, cancellationToken);

        DependencyHarness.AssertCompiles(compilation, cancellationToken);

        return DependencyHarness.Findings(
            await DependencyHarness.WithAnalyzers(compilation, new MetricAnalyzer(), yaml, properties).GetAnalyzerDiagnosticsAsync(cancellationToken));
    }

    public static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        Compilation compilation,
        string? yaml,
        IReadOnlyDictionary<string, string>? properties,
        CancellationToken cancellationToken)
        => DependencyHarness.Findings(await DependencyHarness.WithAnalyzers(compilation, new MetricAnalyzer(), yaml, properties).GetAnalyzerDiagnosticsAsync(cancellationToken));

    public static CSharpCompilation Compile(IEnumerable<string> sources, CancellationToken cancellationToken)
        => DependencyHarness.Compile(sources.Select((text, index) => (SourcePath(index), text)), extraReferences: null, cancellationToken);

    public static string SourcePath(int index) => string.Create(CultureInfo.InvariantCulture, $"/src/f{index}.cs");

    /// <summary>
    /// What <c>Sy11a.Metrics</c> measures for the symbol with this documentation comment id.
    /// </summary>
    public static CodeMetricData Measure(IEnumerable<string> sources, string documentationId, CancellationToken cancellationToken)
    {
        CSharpCompilation compilation = Compile(sources, cancellationToken);
        CodeMetricData root = CodeMetricData.Compute(new MetricsContext(compilation, cancellationToken));
        return NetAnalyzersHarness.Flatten(root).First(d => string.Equals(d.Symbol.GetDocumentationCommentId(), documentationId, StringComparison.Ordinal));
    }
}
