namespace Sy11a.Gate.Tests;

public sealed class CheckExitCodesTests
{
    [Fact]
    public void Constants_AreZeroOneTwo()
    {
        Assert.Equal(0, CheckExitCodes.Clean);
        Assert.Equal(1, CheckExitCodes.Findings);
        Assert.Equal(2, CheckExitCodes.ToolFailure);
    }

    [Theory]
    [InlineData(CheckStatus.Clean, 0)]
    [InlineData(CheckStatus.NothingAffected, 0)]
    [InlineData(CheckStatus.Findings, 1)]
    [InlineData(CheckStatus.Error, 2)]
    public void For_MapsStatusToExitCode(CheckStatus status, int expected) => Assert.Equal(expected, CheckExitCodes.For(status));

    [Fact]
    public void For_CoversEveryStatusValue()
    {
        foreach (CheckStatus status in Enum.GetValues<CheckStatus>())
        {
            Assert.InRange(CheckExitCodes.For(status), 0, 2);
        }
    }
}
