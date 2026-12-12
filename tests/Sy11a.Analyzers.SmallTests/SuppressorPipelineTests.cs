using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// The cases every SYS suppressor shares through its one base, <c>PolicySuppressor</c> (#987, #653), parameterised over
/// (suppressor, rule): a suppressor decides when a policy finding is hidden, so the pipeline must hide no more than the
/// suppressor's own filter says. Each suppressor's case is one compilation with a finding in scope and a finding of the
/// same id out of scope.
/// </summary>
public sealed class SuppressorPipelineTests
{
    private static SuppressorCase CaseOf(string suppressionId)
    {
        return suppressionId switch
        {
            "SYS0001" => MakeTypesInternalSuppressorTests.PipelineCase(),
            "SYS0002" => ReflectionActivatedTypeSuppressorTests.PipelineCase(),
            "SYS0003" => OpenIddictPassThroughSuppressorTests.PipelineCase(),
            "SYS0004" => ExpressionTreeComparisonSuppressorTests.PipelineCase(),
            "SYS0005" => InterfaceForwarderSuppressorTests.PipelineCase(),
            "SYS0006" => DispatchProxyBaseSuppressorTests.PipelineCase(),
            _ => throw new ArgumentOutOfRangeException(nameof(suppressionId), suppressionId, message: null),
        };
    }

    private static async Task<Dictionary<string, bool>> RunAsync(SuppressorCase suppressorCase, string reportedId)
    {
        ImmutableArray<Diagnostic> diagnostics = await SuppressorHarness.RunAsync(
            suppressorCase.Compilation, suppressorCase.StandIn(reportedId), suppressorCase.Suppressor);
        return SuppressorHarness.SuppressedBySpan(diagnostics, reportedId);
    }

    // The suppressor's case reported as rule: whether the in-scope and the out-of-scope finding came back suppressed.
    private static async Task<(bool InScope, bool OutOfScope)> SuppressedVerdictsAsync(string suppressionId, string rule)
    {
        SuppressorCase suppressorCase = CaseOf(suppressionId);

        Dictionary<string, bool> bySpan = await RunAsync(suppressorCase, rule);

        return (bySpan[suppressorCase.InScope], bySpan[suppressorCase.OutOfScope]);
    }

    [Theory]
    [InlineData("SYS0001", "CA1515")]
    [InlineData("SYS0002", "MA0182")]
    [InlineData("SYS0003", "CA5391")]
    [InlineData("SYS0004", "CA1862")]
    [InlineData("SYS0005", "VSTHRD202")]
    [InlineData("SYS0006", "MA0053")]
    [InlineData("SYS0006", "CA1852")]
    public async Task AnOutOfScopeFindingNextToASuppressedOne_IsStillReportedAsync(string suppressionId, string rule) =>
        Assert.Equal((InScope: true, OutOfScope: false), await SuppressedVerdictsAsync(suppressionId, rule));

    [Theory]
    [InlineData("SYS0001", "CA1822")]
    [InlineData("SYS0002", "CA1515")]
    [InlineData("SYS0003", "CA1515")]
    [InlineData("SYS0004", "CA1822")]
    [InlineData("SYS0005", "MA0214")]
    [InlineData("SYS0006", "CA1822")]
    public async Task AnotherRuleOnAnInScopeNode_IsNotSuppressedAsync(string suppressionId, string otherRule) =>
        Assert.Equal((InScope: false, OutOfScope: false), await SuppressedVerdictsAsync(suppressionId, otherRule));

    [Theory]
    [InlineData("SYS0001", "CA1515")]
    [InlineData("SYS0002", "MA0182")]
    [InlineData("SYS0003", "CA5391")]
    [InlineData("SYS0004", "CA1862")]
    public void SupportedSuppression_IsTheOneDescriptorForItsRule(string suppressionId, string rule)
    {
        DiagnosticSuppressor suppressor = CaseOf(suppressionId).Suppressor;

        SuppressionDescriptor descriptor = Assert.Single(suppressor.SupportedSuppressions);

        Assert.Equal(suppressionId, descriptor.Id);
        Assert.Equal(rule, descriptor.SuppressedDiagnosticId);
        Assert.Contains("decision 0005", descriptor.Justification.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A suppressor with several descriptors (#987 base, SYS0006): one descriptor per rule, all under the suppressor's id.
    [Theory]
    [InlineData("SYS0006", "MA0053,CA1852")]
    public void SupportedSuppressions_AreOneDescriptorPerRule(string suppressionId, string rules)
    {
        DiagnosticSuppressor suppressor = CaseOf(suppressionId).Suppressor;

        Assert.Equal(rules.Split(','), suppressor.SupportedSuppressions.Select(descriptor => descriptor.SuppressedDiagnosticId), StringComparer.Ordinal);
        Assert.All(suppressor.SupportedSuppressions, descriptor => Assert.Equal(suppressionId, descriptor.Id));
        Assert.All(
            suppressor.SupportedSuppressions,
            descriptor => Assert.Contains("decision 0005", descriptor.Justification.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }
}
