namespace Sy11a.Analyzers.Architecture;

public enum MetricFindingKind
{
    OverThreshold,
    WorseThanDebt,
    DebtTooHigh,
    DebtWithinThreshold,
    DebtSymbolGone,
    DebtNotApplicable,
    Watch,
}
