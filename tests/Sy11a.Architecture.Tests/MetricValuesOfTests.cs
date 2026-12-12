using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Analyzers.Architecture;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// <c>MetricEvaluator.ValuesOf</c> and <c>MetricValue</c>: the per-symbol form of the rule table agrees with
/// <c>MetricEvaluator.Evaluate</c>, gives only the node's own values, and compares values in the rule's direction.
/// </summary>
public sealed class MetricValuesOfTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static MetricSubject[] Subjects()
    {
        return
        [
            MetricSubjects.Complexity(16, "a"),
            MetricSubjects.Complexity(5, "b"),
            MetricSubjects.TypeCoupling(81, "c"),
            MetricSubjects.MethodCoupling(36, "d"),
            MetricSubjects.PropertyCoupling(36, "e"),
            MetricSubjects.Depth(4, "f"),
            MetricSubjects.Maintainability(19, "g"),
            MetricSubjects.Maintainability(59, "h"),
        ];
    }

    private static CodeMetricData Root(IEnumerable<string> sources)
    {
        CSharpCompilation compilation = MetricHarness.Compile(sources, Token);
        return CodeMetricData.Compute(new MetricsContext(compilation, Token));
    }

    private static string Id(CodeMetricData node) => node.Symbol.GetDocumentationCommentId() ?? node.Symbol.ToDisplayString();

    [Fact]
    public void ValuesOf_OverThresholdValues_AgreeWithEvaluateOnEveryNode()
    {
        CodeMetricData root = Root(Subjects().Select(s => s.Source));

        HashSet<(string Symbol, string Key, int Value, int Threshold)> fromValues = [];
        foreach (CodeMetricData node in NetAnalyzersHarness.Flatten(root))
        {
            foreach (MetricValue value in MetricEvaluator.ValuesOf(node).Where(v => v.IsOverThreshold))
            {
                fromValues.Add((Id(node), value.Key, value.Value, value.Threshold));
            }
        }

        HashSet<(string Symbol, string Key, int Value, int Threshold)> fromEvaluate =
        [
            .. MetricEvaluator.Evaluate(root, [])
                .Where(f => f.Kind is MetricFindingKind.OverThreshold)
                .Select(f => (f.Symbol!.GetDocumentationCommentId() ?? f.Symbol.ToDisplayString(), f.Key, f.Value, f.Threshold)),
        ];

        Assert.NotEmpty(fromEvaluate);
        Assert.Contains(fromEvaluate, t => t.Key is "cyclomatic_complexity");
        Assert.Contains(fromEvaluate, t => t.Key is "class_coupling");
        Assert.Contains(fromEvaluate, t => t.Key is "depth_of_inheritance");
        Assert.Contains(fromEvaluate, t => t.Key is "maintainability_index");
        Assert.True(fromValues.SetEquals(fromEvaluate), "ValuesOf and Evaluate disagree on the over-threshold set.");
    }

    [Fact]
    public void ValuesOf_AMethod_GivesItsOwnValuesInRuleOrderWithoutInheritanceDepth()
    {
        MetricSubject subject = MetricSubjects.Complexity(7);
        CodeMetricData node = MetricHarness.Measure([subject.Source], subject.DocumentationId, Token);

        ImmutableArray<MetricValue> values = MetricEvaluator.ValuesOf(node);

        Assert.Equal(SymbolKind.Method, node.Symbol.Kind);
        Assert.Equal(["cyclomatic_complexity", "maintainability_index", "class_coupling"], values.Select(v => v.Key), StringComparer.Ordinal);
        MetricValue complexity = values[0];
        Assert.Equal(7, complexity.Value);
        Assert.Equal(15, complexity.Threshold);
        Assert.True(complexity.IsWorseWhenHigher);
        Assert.False(values[1].IsWorseWhenHigher);
    }

    [Fact]
    public void ValuesOf_AType_GivesItsOwnValuesInRuleOrderWithoutComplexity()
    {
        MetricSubject subject = MetricSubjects.Depth(2);
        CodeMetricData node = MetricHarness.Measure([subject.Source], subject.DocumentationId, Token);

        ImmutableArray<MetricValue> values = MetricEvaluator.ValuesOf(node);

        Assert.Equal(SymbolKind.NamedType, node.Symbol.Kind);
        Assert.NotEmpty(node.Children);
        Assert.Equal(["maintainability_index", "class_coupling", "depth_of_inheritance"], values.Select(v => v.Key), StringComparer.Ordinal);
        Assert.Equal(2, values[2].Value);
        Assert.Equal(3, values[2].Threshold);
        Assert.Equal(80, values[1].Threshold);
    }

    [Fact]
    public void ValuesOf_Null_Throws() => _ = Assert.Throws<ArgumentNullException>(() => MetricEvaluator.ValuesOf(null!));

    [Theory]
    [InlineData("cyclomatic_complexity", 14, 15, true, false)]
    [InlineData("cyclomatic_complexity", 15, 15, true, false)]
    [InlineData("cyclomatic_complexity", 16, 15, true, true)]
    [InlineData("maintainability_index", 21, 20, false, false)]
    [InlineData("maintainability_index", 20, 20, false, false)]
    [InlineData("maintainability_index", 19, 20, false, true)]
    public void IsOverThreshold_FollowsTheDirectionOfTheRule(string key, int value, int threshold, bool higherIsWorse, bool expected)
    {
        MetricValue metric = new(key: key, value: value, threshold: threshold, isWorseWhenHigher: higherIsWorse);

        Assert.Equal(expected, metric.IsOverThreshold);
        Assert.Equal(key, metric.Key);
        Assert.Equal(value, metric.Value);
        Assert.Equal(threshold, metric.Threshold);
        Assert.Equal(higherIsWorse, metric.IsWorseWhenHigher);
    }

    [Theory]
    [InlineData(true, 9, 8, true)]
    [InlineData(true, 8, 9, false)]
    [InlineData(true, 8, 8, false)]
    [InlineData(false, 8, 9, true)]
    [InlineData(false, 9, 8, false)]
    [InlineData(false, 8, 8, false)]
    public void IsWorseThan_FollowsTheDirectionOfTheRule(bool higherIsWorse, int value, int otherValue, bool expected)
    {
        MetricValue metric = new(key: "k", value: value, threshold: 10, isWorseWhenHigher: higherIsWorse);
        MetricValue other = new(key: "k", value: otherValue, threshold: 10, isWorseWhenHigher: higherIsWorse);

        Assert.Equal(expected, metric.IsWorseThan(other));
    }

    [Fact]
    public void IsWorseThan_Null_Throws()
    {
        MetricValue metric = new(key: "k", value: 1, threshold: 10, isWorseWhenHigher: true);

        _ = Assert.Throws<ArgumentNullException>(() => metric.IsWorseThan(null!));
    }

    [Fact]
    public void IsWorseThan_AnotherKey_Throws()
    {
        MetricValue metric = new(key: "k", value: 1, threshold: 10, isWorseWhenHigher: true);
        MetricValue other = new(key: "other", value: 1, threshold: 10, isWorseWhenHigher: true);

        _ = Assert.Throws<ArgumentException>(() => metric.IsWorseThan(other));
    }
}
