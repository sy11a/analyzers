namespace Sy11a.Analyzers.Architecture;

// Package policy from the #142 corpus audit (docs/cases/0003-architecture-gate/corpus-142.md).
// A value is a finding when it is strictly over the threshold (under, for the maintainability
// index). A change here is a policy change.
internal static class MetricThresholds
{
    public const int CyclomaticComplexity = 15;

    public const int MaintainabilityIndex = 20;

    public const int ClassCouplingNamedType = 80;

    public const int ClassCouplingMember = 35;

    public const int DepthOfInheritance = 3;
}
