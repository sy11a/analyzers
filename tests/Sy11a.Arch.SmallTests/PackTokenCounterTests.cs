using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The token estimate of the context pack: <c>ceil(UTF-8 bytes / 4)</c>; and the two numbers of <see cref="PackPolicy"/> that are pinned.
/// </summary>
public sealed class PackTokenCounterTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData("a", 1)]
    [InlineData("abcd", 1)]
    [InlineData("abcde", 2)]
    [InlineData("abcdefgh", 2)]
    [InlineData("abcdefghi", 3)]
    [InlineData("é", 1)]
    [InlineData("éé", 1)]
    [InlineData("ééé", 2)]
    [InlineData("€", 1)]
    [InlineData("€€", 2)]
    public void EstimateTokens_IsTheUtf8ByteCountDividedByFourRoundedUp(string text, int expected)
        => Assert.Equal(expected, PackTokenCounter.EstimateTokens(text));

    [Fact]
    public void BudgetTokens_IsTwoThousand() => Assert.Equal(2000, PackPolicy.BudgetTokens);

    [Fact]
    public void MetricWatchShare_IsEightyPercent() => Assert.Equal(0.8, PackPolicy.MetricWatchShare);
}
