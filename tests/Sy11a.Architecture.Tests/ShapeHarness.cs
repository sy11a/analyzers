using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Analyzers.Architecture;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Runs the shape analyzer (SYA0201-SYA0205) and the manifest analyzer on in-memory sources: the compilation is named
/// <c>Sample</c> (<see cref="Project"/>), the layer <c>Domain</c> of <see cref="Manifest"/> covers the namespace <c>N</c>, and the marker
/// interfaces live in <c>N</c> too.
/// </summary>
internal static class ShapeHarness
{
    public const string Project = MetricHarness.Project;

    public const string Markers = "namespace N { public interface IAggregateRoot { } public interface IValueObject { } }";

    // SortedSet<T> and SortedDictionary<K,V> live in System.Collections, Collection<T> in System.ObjectModel: neither is in the harness' default references.
    private static readonly MetadataReference[] _collectionReferences =
    [
        .. new[] { "System.Collections.dll", "System.ObjectModel.dll" }
            .Select(name => MetadataReference.CreateFromFile(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, name))),
    ];

    /// <summary>
    /// A manifest whose layer <c>Domain</c> covers <c>N</c> with <paramref name="shapes"/> (a YAML list) and records <paramref name="debt"/>.
    /// With one entry of three lines, the first entry is at 0-based line 7 and each next one three lines further.
    /// </summary>
    public static string Manifest(string shapes, params string[][] debt)
    {
        string[] head = ["version: 1", "layers:", "  Domain:", "    namespaces: [N]", $"    shapes: {shapes}", "rules: []"];
        return Lines(debt.Length is 0 ? head : [.. head, "shape_debt:", .. debt.SelectMany(entry => entry)]);
    }

    public static string[] Entry(string project, string symbol, string rule)
        => [$"  - project: {project}", $"    symbol: '{symbol}'", $"    rule: {rule}"];

    public static async Task<ImmutableArray<Diagnostic>> RunAsync(
        string yaml,
        string source,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? properties = null,
        params string[] moreSources)
    {
        CSharpCompilation compilation = DependencyHarness.Compile(
            new[] { source, Markers }.Concat(moreSources).Select((text, index) => (MetricHarness.SourcePath(index), text)),
            _collectionReferences,
            cancellationToken);

        DependencyHarness.AssertCompiles(compilation, cancellationToken);

        return DependencyHarness.Findings(
            await DependencyHarness.WithAnalyzers(compilation, new ShapeAnalyzer(), yaml, properties).GetAnalyzerDiagnosticsAsync(cancellationToken));
    }

    /// <summary>
    /// Each diagnostic as <c>ID text-at-its-location</c>, ordinally sorted: the identifier of the offending declaration, or
    /// <c>architecture.yaml</c> for a diagnostic located in the manifest.
    /// </summary>
    public static string[] Summaries(ImmutableArray<Diagnostic> found)
        => [.. found.Select(d => Summary(d)).Order(StringComparer.Ordinal)];

    public static string[] Sorted(params string[] expected) => [.. expected.Order(StringComparer.Ordinal)];

    public static Diagnostic Only(ImmutableArray<Diagnostic> found, string summary)
        => Assert.Single(found, d => string.Equals(Summary(d), summary, StringComparison.Ordinal));

    private static string Summary(Diagnostic diagnostic)
        => diagnostic.Id + " " + (diagnostic.Location.IsInSource ? DependencyHarness.TextOf(diagnostic.Location) : "architecture.yaml");
}
