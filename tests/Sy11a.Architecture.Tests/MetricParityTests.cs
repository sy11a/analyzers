using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// The boundary of SYA0101 to SYA0104 is the boundary of CA1502, CA1505, CA1506 and CA1501 configured at the policy
/// thresholds (0003 plan, "Parity"): on symbols exactly at and just past each threshold, both report the same symbols
/// with the same values.
/// </summary>
public sealed partial class MetricParityTests
{
    private static readonly Dictionary<string, string> _counterpart = new(StringComparer.Ordinal)
    {
        ["CA1501"] = "SYA0104",
        ["CA1502"] = "SYA0101",
        ["CA1505"] = "SYA0102",
        ["CA1506"] = "SYA0103",
    };

    // The CodeMetricsConfig.txt of the NetAnalyzers side mirrors the #142 policy values in MetricThresholds.
    private const string PolicyConfig = """
        CA1501: 3
        CA1502: 15
        CA1505: 20
        CA1506(Type): 80
        CA1506(Method): 35
        CA1506(Property): 35
        CA1506(Field): 35
        CA1506(Event): 35
        """;

    [GeneratedRegex(@"(?:of|with) (?<value>\d+)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ValueInMessage { get; }

    [Fact]
    public async Task AtThePolicyThresholds_BothReportTheSameSymbolsWithTheSameValuesAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string[] sources = ParitySources();

        NetAnalyzersHarness.Reported[] expected = await NetAnalyzersHarness.RunAsync(sources, PolicyConfig);

        CSharpCompilation compilation = SubjectCompilation.Create(sources, cancellationToken);
        ImmutableArray<Diagnostic> found = await MetricHarness.AnalyzeAsync(compilation, MetricHarness.NoDebt, properties: null, cancellationToken);

        string[] fromNetAnalyzers = ExpectedLines(expected);
        string[] fromSya = ActualLines(found);

        Assert.NotEmpty(fromNetAnalyzers);
        Assert.Equal(fromNetAnalyzers, fromSya, StringComparer.Ordinal);
        foreach (string id in _counterpart.Values)
        {
            Assert.Contains(fromSya, line => line.StartsWith(id + "|", StringComparison.Ordinal));
        }
    }

    private static string[] ParitySources()
    {
        return
        [
            MetricSubjects.Complexity(15, "A").Source,
            MetricSubjects.Complexity(16, "B").Source,
            MetricSubjects.Depth(3, "C").Source,
            MetricSubjects.Depth(4, "D").Source,
            MetricSubjects.TypeCoupling(80, "E").Source,
            MetricSubjects.TypeCoupling(81, "F").Source,
            MetricSubjects.MethodCoupling(35, "G").Source,
            MetricSubjects.MethodCoupling(36, "H").Source,
            MetricSubjects.PropertyCoupling(35, "I").Source,
            MetricSubjects.PropertyCoupling(36, "J").Source,
            MetricSubjects.FieldCoupling(35, "K").Source,
            MetricSubjects.FieldCoupling(36, "L").Source,
            MetricSubjects.Maintainability(20, "M").Source,
            MetricSubjects.Maintainability(19, "N").Source,
            MetricSubjects.EventCoupling(35, "O").Source,
            MetricSubjects.EventCoupling(36, "P").Source,
        ];
    }

    private static string[] ExpectedLines(NetAnalyzersHarness.Reported[] expected)
        => [.. expected.Select(r => string.Create(CultureInfo.InvariantCulture, $"{_counterpart[r.RuleId]}|{r.LocationKey}|{r.Value}")).Order(StringComparer.Ordinal)];

    private static string[] ActualLines(ImmutableArray<Diagnostic> found)
    {
        return
        [
            .. found
                .Where(d => d.Id.StartsWith("SYA01", StringComparison.Ordinal))
                .Select(d => $"{d.Id}|{SubjectCompilation.LocationKey(d.Location)}|{ValueInMessage.Match(ManifestHarness.MessageOf(d)).Groups["value"].Value}")
                .Order(StringComparer.Ordinal),
        ];
    }
}
