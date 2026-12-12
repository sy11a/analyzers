using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// SYA0105 and SYA0106 through the analyzer: the metric debt of architecture.yaml (0003 R-052, S-4).
/// </summary>
public sealed class MetricDebtTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string[] Entry(string project, string symbol, params string[] metrics)
        => [$"  - project: {project}", $"    symbol: '{symbol}'", .. metrics.Select(metric => "    " + metric)];

    private static string Manifest(params string[][] entries)
        => Lines(["version: 1", "rules: []", "metric_debt:", .. entries.SelectMany(entry => entry)]);

    private static Diagnostic[] About(ImmutableArray<Diagnostic> found, MetricSubject subject)
        => [.. found.Where(d => MessageOf(d).Contains(subject.Display, StringComparison.Ordinal) || MessageOf(d).Contains(subject.DocumentationId, StringComparison.Ordinal))];

    private static void AssertStale(Diagnostic diagnostic, string symbol, string metric, string note, int line)
        => AssertManifestError(diagnostic, "SYA0106", $"the {metric} debt of '{symbol}' in architecture.yaml {note}{FixClauses.Sya0106}", line);

    // ---- cyclomatic complexity: over the threshold with an entry ----

    [Fact]
    public async Task ComplexityWorseThanTheDebt_IsSya0105Async()
    {
        MetricSubject subject = MetricSubjects.Complexity(30);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "cyclomatic_complexity: 28")), [subject.Source], Token);

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0105", only.Id, StringComparer.Ordinal);
        Assert.Equal($"'{subject.Display}' has a cyclomatic_complexity of 30, worse than the debt of 28 recorded in architecture.yaml" + FixClauses.Sya0105, MessageOf(only), StringComparer.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, only.Severity);
        Assert.Equal(MetricHarness.SourcePath(0), only.Location.GetLineSpan().Path, StringComparer.Ordinal);
        Assert.Equal("M", DependencyHarness.TextOf(only.Location), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ComplexityEqualToTheDebt_IsSilentAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(30);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "cyclomatic_complexity: 30")), [subject.Source], Token);

        Assert.Empty(found);
    }

    [Fact]
    public async Task ComplexityBetterThanTheDebt_IsSya0106TooHighAtTheEntryAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(30);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "cyclomatic_complexity: 33")), [subject.Source], Token);

        AssertStale(Assert.Single(found), subject.DocumentationId, "cyclomatic_complexity", "is too high: the value is now 30", line: 3);
    }

    [Fact]
    public async Task AnEntryThatRecordsAnotherMetric_LeavesThisOneToTheThresholdRuleAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(30);
        string index = MetricSubjects.Data(subject).MaintainabilityIndex.ToString(CultureInfo.InvariantCulture);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, $"maintainability_index: {index}")), [subject.Source], Token);

        Assert.Equal(["SYA0101", "SYA0106"], [.. found.Select(d => d.Id).Order(StringComparer.Ordinal)]);
        Assert.Equal(
            $"'{subject.Display}' has a cyclomatic complexity of 30, over the limit of 15" + FixClauses.Sya0101,
            MessageOf(found.Single(d => d.Id is "SYA0101")),
            StringComparer.Ordinal);
        AssertStale(found.Single(d => d.Id is "SYA0106"), subject.DocumentationId, "maintainability_index", $"is stale: the value is now {index}, within the limit of 20", line: 3);
    }

    // ---- stale entries ----

    [Fact]
    public async Task AnEntryWithinTheLimit_IsSya0106StaleAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(10);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "cyclomatic_complexity: 30")), [subject.Source], Token);

        AssertStale(Assert.Single(found), subject.DocumentationId, "cyclomatic_complexity", "is stale: the value is now 10, within the limit of 15", line: 3);
    }

    [Fact]
    public async Task AnEntryAtTheLimit_IsSya0106StaleAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(15);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "cyclomatic_complexity: 30")), [subject.Source], Token);

        AssertStale(Assert.Single(found), subject.DocumentationId, "cyclomatic_complexity", "is stale: the value is now 15, within the limit of 15", line: 3);
    }

    [Fact]
    public async Task AnEntryWhoseSymbolIsGone_IsSya0106Async()
    {
        MetricSubject subject = MetricSubjects.Complexity(10);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, "M:N.C.Gone", "cyclomatic_complexity: 30")), [subject.Source], Token);

        AssertStale(Assert.Single(found), "M:N.C.Gone", "cyclomatic_complexity", "is stale: the symbol no longer exists", line: 3);
    }

    [Fact]
    public async Task AMetricThatDoesNotApplyToTheKind_IsSya0106Async()
    {
        MetricSubject subject = MetricSubjects.Complexity(10);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, "T:N.C", "cyclomatic_complexity: 30")), [subject.Source], Token);

        AssertStale(Assert.Single(found), "T:N.C", "cyclomatic_complexity", "is stale: the metric does not apply to this symbol", line: 3);
    }

    [Fact]
    public async Task AMethodWithADepthOfInheritanceEntry_IsSya0106NotApplicableAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(10);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "depth_of_inheritance: 6")), [subject.Source], Token);

        AssertStale(Assert.Single(found), subject.DocumentationId, "depth_of_inheritance", "is stale: the metric does not apply to this symbol", line: 3);
    }

    [Fact]
    public async Task AnEntryWithTwoStaleMetrics_IsOneSya0106PerMetricAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(10);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(
            Manifest(Entry(MetricHarness.Project, "M:N.C.Gone", "cyclomatic_complexity: 30", "class_coupling: 50")),
            [subject.Source],
            Token);

        Assert.Equal(2, found.Length);
        AssertStale(found.Single(d => MessageOf(d).Contains("cyclomatic_complexity", StringComparison.Ordinal)), "M:N.C.Gone", "cyclomatic_complexity", "is stale: the symbol no longer exists", line: 3);
        AssertStale(found.Single(d => MessageOf(d).Contains("class_coupling", StringComparison.Ordinal)), "M:N.C.Gone", "class_coupling", "is stale: the symbol no longer exists", line: 3);
    }

    [Fact]
    public async Task AStaleEntry_IsLocatedAtItsOwnLineAmongSeveralAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(30);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(
            Manifest(
                Entry(MetricHarness.Project, subject.DocumentationId, "cyclomatic_complexity: 30"),
                Entry(MetricHarness.Project, "M:N.C.Gone", "cyclomatic_complexity: 30")),
            [subject.Source],
            Token);

        AssertStale(Assert.Single(found), "M:N.C.Gone", "cyclomatic_complexity", "is stale: the symbol no longer exists", line: 6);
    }

    // ---- entries of another project ----

    [Fact]
    public async Task AnEntryOfAnotherProject_DoesNotMatchAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(30);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry("Other", subject.DocumentationId, "cyclomatic_complexity: 30")), [subject.Source], Token);

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0101", only.Id, StringComparer.Ordinal);
    }

    [Fact]
    public async Task AnEntryOfAnotherProject_NeitherGoesStaleNorIsReportedAsGoneAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(10);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(
            Manifest(
                Entry("Other", subject.DocumentationId, "cyclomatic_complexity: 30"),
                Entry("Other", "M:N.C.Gone", "class_coupling: 1"),
                Entry("sample", "M:N.C.AlsoGone", "class_coupling: 1")),
            [subject.Source],
            Token);

        Assert.Empty(found);
    }

    // ---- the other metrics ----

    [Fact]
    public async Task MaintainabilityLowerThanTheDebt_IsSya0105Async()
    {
        MetricSubject subject = MetricSubjects.Maintainability(9);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "maintainability_index: 12")), [subject.Source], Token);

        Diagnostic only = Assert.Single(About(found, subject));
        Assert.Equal("SYA0105", only.Id, StringComparer.Ordinal);
        Assert.Equal($"'{subject.Display}' has a maintainability_index of 9, worse than the debt of 12 recorded in architecture.yaml" + FixClauses.Sya0105, MessageOf(only), StringComparer.Ordinal);
    }

    [Fact]
    public async Task MaintainabilityEqualToTheDebt_IsSilentAsync()
    {
        MetricSubject subject = MetricSubjects.Maintainability(9);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "maintainability_index: 9")), [subject.Source], Token);

        Assert.Empty(About(found, subject));
    }

    [Fact]
    public async Task MaintainabilityHigherThanTheDebt_IsSya0106TooHighAsync()
    {
        MetricSubject subject = MetricSubjects.Maintainability(9);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "maintainability_index: 7")), [subject.Source], Token);

        AssertStale(Assert.Single(About(found, subject)), subject.DocumentationId, "maintainability_index", "is too high: the value is now 9", line: 3);
    }

    [Fact]
    public async Task MaintainabilityAtTheLimitWithAnEntry_IsSya0106StaleAsync()
    {
        MetricSubject subject = MetricSubjects.Maintainability(20);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "maintainability_index: 8")), [subject.Source], Token);

        AssertStale(Assert.Single(About(found, subject)), subject.DocumentationId, "maintainability_index", "is stale: the value is now 20, within the limit of 20", line: 3);
    }

    [Fact]
    public async Task DepthWorseThanTheDebt_IsSya0105Async()
    {
        MetricSubject subject = MetricSubjects.Depth(7);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "depth_of_inheritance: 6")), [subject.Source], Token);

        Diagnostic only = Assert.Single(About(found, subject));
        Assert.Equal("SYA0105", only.Id, StringComparer.Ordinal);
        Assert.Equal($"'{subject.Display}' has a depth_of_inheritance of 7, worse than the debt of 6 recorded in architecture.yaml" + FixClauses.Sya0105, MessageOf(only), StringComparer.Ordinal);
    }

    [Fact]
    public async Task DepthBetterThanTheDebt_IsSya0106TooHighAsync()
    {
        MetricSubject subject = MetricSubjects.Depth(7);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "depth_of_inheritance: 8")), [subject.Source], Token);

        AssertStale(Assert.Single(About(found, subject)), subject.DocumentationId, "depth_of_inheritance", "is too high: the value is now 7", line: 3);
    }

    [Fact]
    public async Task TypeCouplingEqualToTheDebt_IsSilentAndWorseIsSya0105Async()
    {
        MetricSubject subject = MetricSubjects.TypeCoupling(100);

        ImmutableArray<Diagnostic> equal = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "class_coupling: 100")), [subject.Source], Token);
        ImmutableArray<Diagnostic> worse = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "class_coupling: 98")), [subject.Source], Token);

        Assert.Empty(equal);
        Diagnostic only = Assert.Single(worse);
        Assert.Equal("SYA0105", only.Id, StringComparer.Ordinal);
        Assert.Equal($"'{subject.Display}' has a class_coupling of 100, worse than the debt of 98 recorded in architecture.yaml" + FixClauses.Sya0105, MessageOf(only), StringComparer.Ordinal);
    }

    [Fact]
    public async Task MemberCouplingWithAnEntryThatRecordsAnotherMetric_IsSya0103Async()
    {
        MetricSubject subject = MetricSubjects.MethodCoupling(36);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(Manifest(Entry(MetricHarness.Project, subject.DocumentationId, "cyclomatic_complexity: 30")), [subject.Source], Token);

        Assert.Equal(["SYA0103", "SYA0106"], [.. found.Select(d => d.Id).Order(StringComparer.Ordinal)]);
        AssertStale(found.Single(d => d.Id is "SYA0106"), subject.DocumentationId, "cyclomatic_complexity", "is stale: the value is now 1, within the limit of 15", line: 3);
    }
}
