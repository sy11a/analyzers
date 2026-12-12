using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class TierLimitsTests
{
    [Theory]
    [InlineData("small", 1, "1m")]
    [InlineData("medium", 5.5, "5.5m")]
    [InlineData("large", 15, "15m")]
    public void TryGet_ReturnsTheTierLimit(string tier, double minutes, string mtpTimeout)
    {
        Assert.True(TierLimits.TryGet(tier, out TestTierLimit limit));

        Assert.Equal(tier, limit.Tier);
        Assert.Equal(minutes, limit.Minutes);
        Assert.Equal(mtpTimeout, limit.MtpTimeout);
        Assert.Equal(TimeSpan.FromMinutes(minutes + 1), limit.HardStopDelay);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Small")]
    [InlineData("huge")]
    public void TryGet_Rejects_InvalidTiers(string? tier)
        => Assert.False(TierLimits.TryGet(tier, out _));

    [Fact]
    public void Rank_OrdersSmallBeforeMediumBeforeLarge()
    {
        Assert.True(TierLimits.Rank("small") < TierLimits.Rank("medium"));
        Assert.True(TierLimits.Rank("medium") < TierLimits.Rank("large"));
    }
}
