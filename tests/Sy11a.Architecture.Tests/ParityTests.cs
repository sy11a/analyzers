using System.Globalization;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// R-061: <c>Sy11a.Metrics</c> measures what CA1501, CA1502, CA1505 and CA1506 of the SDK's NetAnalyzers measure. Each rule
/// runs with the lowest threshold for every symbol kind, so it reports every symbol it can, and the values in its messages
/// are compared with <see cref="Sy11a.Metrics.CodeMetricData"/> symbol by symbol, computed in the same load context.
/// </summary>
public sealed class ParityTests
{
    public static TheoryData<string> Rules => [.. NetAnalyzersHarness.RuleIds];

    [Theory]
    [MemberData(nameof(Rules))]
    public async Task RuleValuesEqualSy11aMetricsForEverySymbolAsync(string ruleId)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string[] sources = ParitySources.All();

        NetAnalyzersHarness.Reported[] diagnostics = await NetAnalyzersHarness.RunAsync(sources, NetAnalyzersHarness.EveryThresholdLowest());
        string[] reported =
        [
            .. diagnostics
                .Where(d => d.RuleId == ruleId)
                .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.LocationKey}|{d.SymbolName}={d.Value}"))
                .Order(StringComparer.Ordinal),
        ];

        // Sy11a.Metrics runs in the same load context, on the same Roslyn, as the analyzer.
        string[] measured = [.. NetAnalyzersHarness.Measure(sources, ruleId).Order(StringComparer.Ordinal)];

        Assert.NotEmpty(reported);
        Assert.Equal(reported, measured, StringComparer.Ordinal);
    }
}
