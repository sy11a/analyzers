using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// When the metric rules run (0003 R-021, R-031, S-5).
/// </summary>
public sealed class MetricRunTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("build_property.IsTestProject", "true")]
    [InlineData("build_property.IsTestingPlatformApplication", "true")]
    public async Task ATestProject_StillGetsTheMetricRulesAsync(string key, string value)
    {
        MetricSubject subject = MetricSubjects.Complexity(16);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(MetricHarness.NoDebt, [subject.Source], Token, DependencyHarness.Properties(key, value));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0101", only.Id, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ATestProject_StillGetsTheDebtRulesAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(10);
        string yaml = Lines("version: 1", "rules: []", "metric_debt:", "  - project: Sample", $"    symbol: '{subject.DocumentationId}'", "    cyclomatic_complexity: 30");

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(yaml, [subject.Source], Token, DependencyHarness.Properties("build_property.IsTestProject", "true"));

        Assert.Equal("SYA0106", Assert.Single(found).Id, StringComparer.Ordinal);
    }

    [Fact]
    public async Task AnInvalidManifest_ReportsOnlySya0901Async()
    {
        MetricSubject subject = MetricSubjects.Complexity(30);
        string yaml = Lines(
            "version: 1",
            "rules:",
            "  - from: Nowhere",
            "    to: [Nowhere]",
            "    principle: p",
            "metric_debt:",
            "  - project: Sample",
            $"    symbol: '{subject.DocumentationId}'",
            "    cyclomatic_complexity: 30");

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(yaml, [subject.Source], Token);

        Assert.NotEmpty(found);
        Assert.All(found, d => Assert.Equal("SYA0901", d.Id, StringComparer.Ordinal));
    }

    [Fact]
    public async Task NoManifest_GivesNoMetricRulesAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(30);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(yaml: null, [subject.Source], Token);

        Assert.DoesNotContain(found, d => d.Id.StartsWith("SYA01", StringComparison.Ordinal));
    }
}
