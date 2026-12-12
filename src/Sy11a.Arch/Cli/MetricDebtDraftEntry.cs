namespace Sy11a.Arch.Cli;

internal sealed record MetricDebtDraftEntry(string Project, string Symbol, int? CyclomaticComplexity, int? MaintainabilityIndex, int? ClassCoupling, int? DepthOfInheritance);
