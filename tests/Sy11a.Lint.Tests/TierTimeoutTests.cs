namespace Sy11a.Lint.Tests;

public sealed class TierTimeoutTests
{
    [Theory]
    [InlineData("small", 1)]
    [InlineData("medium", 5)]
    [InlineData("large", 15)]
    public void Of_IsTheTierTimeoutOfTheSpec(string tier, int minutes)
        => Assert.Equal(TimeSpan.FromMinutes(minutes), TierTimeout.Of(tier));

    [Theory]
    [InlineData("small", 54)]
    [InlineData("medium", 270)]
    [InlineData("large", 810)]
    public void CommandBoundFor_IsNinetyPercentOfTheTierTimeout(string tier, int seconds)
        => Assert.Equal(TimeSpan.FromSeconds(seconds), TierTimeout.CommandBoundFor(tier));

    [Theory]
    [InlineData("small")]
    [InlineData("medium")]
    [InlineData("large")]
    public void CommandBoundFor_NeverReachesTheTierTimeout(string tier)
        => Assert.True(TierTimeout.CommandBoundFor(tier) < TierTimeout.Of(tier));

    [Theory]
    [InlineData("")]
    [InlineData("unit")]
    [InlineData("Large")]
    public void Of_RejectsAnUnknownTier(string tier)
        => Assert.Throws<ArgumentOutOfRangeException>(() => TierTimeout.Of(tier));

    [Fact]
    public void CommandBound_ThisProjectIsLarge_IsTheLargeBound()
        => Assert.Equal(TierTimeout.CommandBoundFor("large"), TierTimeout.CommandBound);
}
