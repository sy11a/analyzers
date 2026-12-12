using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Analyzers.Architecture;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// <c>MetricEvaluator.Watch</c> (0005 R-002 item 4): a (symbol, metric) at 80 % of its threshold or worse is reported,
/// one step better is not, over-threshold values stay in.
/// </summary>
public sealed class MetricWatchTests
{
    private const double Share = 0.8;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static MetricFinding[] Watched(MetricSubject subject, string key)
    {
        CSharpCompilation compilation = MetricHarness.Compile([subject.Source], Token);
        CodeMetricData root = CodeMetricData.Compute(new MetricsContext(compilation, Token));
        ImmutableArray<MetricFinding> findings = MetricEvaluator.Watch(root, Share);
        return
        [
            .. findings.Where(f => string.Equals(f.Key, key, StringComparison.Ordinal)
                && string.Equals(f.Symbol?.GetDocumentationCommentId(), subject.DocumentationId, StringComparison.Ordinal)),
        ];
    }

    private static void AssertWatched(MetricSubject subject, string key, int value, int threshold)
    {
        MetricFinding finding = Assert.Single(Watched(subject, key));
        Assert.Equal(MetricFindingKind.Watch, finding.Kind);
        Assert.Equal(value, finding.Value);
        Assert.Equal(threshold, finding.Threshold);
    }

    [Theory]
    [InlineData(12, true)]
    [InlineData(11, false)]
    [InlineData(15, true)]
    [InlineData(16, true)]
    public void Watch_CyclomaticComplexity_StartsAtTwelveOfFifteen(int value, bool watched)
    {
        MetricSubject subject = MetricSubjects.Complexity(value);

        if (watched)
        {
            AssertWatched(subject, "cyclomatic_complexity", value, 15);
        }
        else
        {
            Assert.Empty(Watched(subject, "cyclomatic_complexity"));
        }
    }

    [Theory]
    [InlineData(28, true)]
    [InlineData(27, false)]
    [InlineData(36, true)]
    public void Watch_ClassCouplingOfAMember_StartsAtTwentyEightOfThirtyFive(int value, bool watched)
    {
        MetricSubject subject = MetricSubjects.MethodCoupling(value);

        if (watched)
        {
            AssertWatched(subject, "class_coupling", value, 35);
        }
        else
        {
            Assert.Empty(Watched(subject, "class_coupling"));
        }
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(63, false)]
    [InlineData(81, true)]
    public void Watch_ClassCouplingOfAType_StartsAtSixtyFourOfEighty(int value, bool watched)
    {
        MetricSubject subject = MetricSubjects.TypeCoupling(value);

        if (watched)
        {
            AssertWatched(subject, "class_coupling", value, 80);
        }
        else
        {
            Assert.Empty(Watched(subject, "class_coupling"));
        }
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(2, false)]
    [InlineData(4, true)]
    public void Watch_DepthOfInheritance_StartsAtThreeOfThree(int value, bool watched)
    {
        MetricSubject subject = MetricSubjects.Depth(value);

        if (watched)
        {
            AssertWatched(subject, "depth_of_inheritance", value, 3);
        }
        else
        {
            Assert.Empty(Watched(subject, "depth_of_inheritance"));
        }
    }

    [Theory]
    [InlineData(25, true)]
    [InlineData(26, false)]
    [InlineData(19, true)]
    public void Watch_MaintainabilityIndex_IsLowerIsWorseWithAWatchBandAboveTwenty(int value, bool watched)
    {
        MetricSubject subject = MetricSubjects.Maintainability(value);

        if (watched)
        {
            AssertWatched(subject, "maintainability_index", value, 20);
        }
        else
        {
            Assert.Empty(Watched(subject, "maintainability_index"));
        }
    }

    [Fact]
    public void Evaluate_IsUnchanged_ItStillReportsNothingAtTheWatchLine()
    {
        MetricSubject subject = MetricSubjects.Complexity(12);
        CSharpCompilation compilation = MetricHarness.Compile([subject.Source], Token);
        CodeMetricData root = CodeMetricData.Compute(new MetricsContext(compilation, Token));

        ImmutableArray<MetricFinding> findings = MetricEvaluator.Evaluate(root, []);

        Assert.DoesNotContain(findings, f => f.Kind is MetricFindingKind.Watch);
        Assert.DoesNotContain(findings, f => string.Equals(f.Key, "cyclomatic_complexity", StringComparison.Ordinal));
    }
}
