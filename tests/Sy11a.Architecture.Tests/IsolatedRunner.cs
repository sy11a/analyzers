using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Runs inside the load context that holds the SDK's own Roslyn, next to the SDK's NetAnalyzers. It must not touch xunit.
/// </summary>
internal static class IsolatedRunner
{
    /// <summary>
    /// Runs CA1501, CA1502, CA1505 and CA1506 on the sources and returns one line per diagnostic:
    /// rule, location key, symbol name and measured value, tab separated.
    /// </summary>
    public static async Task<string[]> RunAsync(string[] sources, string? config, string analyzerPath, CancellationToken cancellationToken)
    {
        CSharpCompilation compilation = SubjectCompilation.Create(sources, cancellationToken);

        AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(typeof(IsolatedRunner).Assembly)!;
        Assembly assembly = context.LoadFromAssemblyPath(analyzerPath);
        Type type = assembly.GetType("Microsoft.CodeQuality.Analyzers.Maintainability.CodeMetrics.CodeMetricsAnalyzer", throwOnError: true)!;
        DiagnosticAnalyzer analyzer = (DiagnosticAnalyzer)Activator.CreateInstance(type)!;

        ImmutableArray<AdditionalText> additionalFiles = [];
        if (config is not null)
        {
            additionalFiles = [new ConfigText(config)];
        }

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers([analyzer], new AnalyzerOptions(additionalFiles, new EmptyOptionsProvider()));
        ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync(cancellationToken);

        if (diagnostics.Any(d => d.Id is "CA1509"))
        {
            throw new InvalidOperationException("CA1509: the CodeMetricsConfig.txt has an invalid entry.");
        }

        Diagnostic? failure = diagnostics.FirstOrDefault(d => d.Id is "AD0001");
        if (failure is not null)
        {
            throw new InvalidOperationException("AD0001: the analyzer threw: " + failure.GetMessage(CultureInfo.InvariantCulture));
        }

        return
        [
            .. diagnostics
                .Where(d => SubjectCompilation.RuleIds.Contains(d.Id))
                .Select(d => string.Join('\t', d.Id, SubjectCompilation.LocationKey(d.Location), SymbolNameOf(d), ValueOf(d))),
        ];
    }

    /// <summary>
    /// Computes <c>Sy11a.Metrics</c> on the sources, here in the load context of the SDK's Roslyn, and returns one line per
    /// symbol the rule reports at its lowest threshold: location key, symbol name and value, as <c>key|name=value</c>.
    /// </summary>
    public static string[] Measure(string[] sources, string ruleId, CancellationToken cancellationToken)
    {
        CSharpCompilation compilation = SubjectCompilation.Create(sources, cancellationToken);
        CodeMetricData root = CodeMetricData.Compute(new MetricsContext(compilation, cancellationToken));

        return
        [
            .. Flatten(root)
                .Select(d => (Data: d, Value: ValueOfMetric(ruleId, d)))
                .Where(m => m.Value is not null)
                .Select(m => string.Create(CultureInfo.InvariantCulture, $"{SubjectCompilation.LocationKey(m.Data.Symbol.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None)}|{m.Data.Symbol.Name}={m.Value}")),
        ];
    }

    private static IEnumerable<CodeMetricData> Flatten(CodeMetricData data)
    {
        yield return data;
        foreach (CodeMetricData child in data.Children.SelectMany(child => Flatten(child)))
        {
            yield return child;
        }
    }

    /// <summary>
    /// The value the rule reports for the symbol, or null where the lowest threshold does not make the rule fire.
    /// </summary>
    private static int? ValueOfMetric(string ruleId, CodeMetricData data)
    {
        return ruleId switch
        {
            "CA1501" => data.Symbol.Kind is SymbolKind.NamedType && data.DepthOfInheritance > 0 ? data.DepthOfInheritance : null,
            "CA1502" => data.CyclomaticComplexity > 0 ? data.CyclomaticComplexity : null,
            "CA1505" => data.MaintainabilityIndex < 101 ? data.MaintainabilityIndex : null,
            "CA1506" => data.CoupledNamedTypes.Count > 0 ? data.CoupledNamedTypes.Count : null,
            _ => throw new ArgumentException($"Not a code metrics rule: {ruleId}", nameof(ruleId)),
        };
    }

    private static string SymbolNameOf(Diagnostic diagnostic)
    {
        string message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        return message[1..message.IndexOf('\'', 1, StringComparison.Ordinal)];
    }

    private static string ValueOf(Diagnostic diagnostic)
    {
        string marker = diagnostic.Id switch
        {
            "CA1501" => "hierarchy '",
            "CA1502" => "complexity of '",
            "CA1505" => "maintainability index of '",
            "CA1506" => "coupled with '",
            _ => throw new ArgumentException($"Not a code metrics rule: {diagnostic.Id}", nameof(diagnostic)),
        };

        string message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        int start = message.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new InvalidOperationException($"No '{marker}' in: {message}");
        }

        start += marker.Length;
        return message[start..message.IndexOf('\'', start, StringComparison.Ordinal)];
    }

    private sealed class ConfigText(string text) : AdditionalText
    {
        public override string Path => "/CodeMetricsConfig.txt";

        public override SourceText? GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    private sealed class EmptyOptionsProvider : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new EmptyOptions();

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class EmptyOptions : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
        {
            value = null;
            return false;
        }
    }
}
