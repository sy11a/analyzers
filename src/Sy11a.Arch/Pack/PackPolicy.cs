namespace Sy11a.Arch.Pack;

// Package policy for the context pack and its on-demand queries (case 0005
// R-001, R-002 item 4). `BudgetTokens` is the size of the rendered pack;
// `MetricWatchShare` is the threshold-share (0.8) the metrics section in P2
// uses to flag symbols that have crossed 80% of a gate.
internal static class PackPolicy
{
    public const int BudgetTokens = 2000;

    public const double MetricWatchShare = 0.8;
}
