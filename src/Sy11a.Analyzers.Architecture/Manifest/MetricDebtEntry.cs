using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class MetricDebtEntry
{
    public MetricDebtEntry(
        string project,
        string symbol,
        int? cyclomaticComplexity,
        int? maintainabilityIndex,
        int? classCoupling,
        int? depthOfInheritance,
        LinePositionSpan span)
    {
        Project = project;
        Symbol = symbol;
        CyclomaticComplexity = cyclomaticComplexity;
        MaintainabilityIndex = maintainabilityIndex;
        ClassCoupling = classCoupling;
        DepthOfInheritance = depthOfInheritance;
        Span = span;
    }

    public string Project { get; }

    public string Symbol { get; }

    public int? CyclomaticComplexity { get; }

    public int? MaintainabilityIndex { get; }

    public int? ClassCoupling { get; }

    public int? DepthOfInheritance { get; }

    public LinePositionSpan Span { get; }
}
