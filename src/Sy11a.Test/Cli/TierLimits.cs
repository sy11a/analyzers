namespace Sy11a.Test.Cli;

// The tier timeout table (operator decision 3 of 2026-10-11): Bazel's defaults.
// The medium tier was raised from 5 to 5.5 minutes on the operator's word of
// 2026-12-09; small and large are unchanged (operator decision 3 of 2026-10-11).
// Tier values are case-sensitive: small, medium, large exactly.
internal static class TierLimits
{
    public static bool TryGet(string? tier, out TestTierLimit limit)
    {
        if (tier is "small")
        {
            limit = new TestTierLimit("small", 1, "1m");
            return true;
        }

        if (tier is "medium")
        {
            limit = new TestTierLimit("medium", 5.5, "5.5m");
            return true;
        }

        if (tier is "large")
        {
            limit = new TestTierLimit("large", 15, "15m");
            return true;
        }

        limit = new TestTierLimit(string.Empty, 0, string.Empty);
        return false;
    }

    // Run order: small, medium, large, then by path (CheckCommand sorts the path).
    // Invalid tiers never get here: TryGet rejects them during selection.
    public static int Rank(string tier)
    {
        if (tier is "small")
        {
            return 0;
        }

        if (tier is "medium")
        {
            return 1;
        }

        return 2;
    }
}
