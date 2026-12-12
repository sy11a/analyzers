using Xunit;

namespace BannedSymbolsXunit3Project;

public sealed class UsageTests
{
    [Fact]
    public void Names_AreReturned()
    {
        Assert.NotEmpty(Usage.Names());
        RetryUsage.NUnitRetry();
        RetryUsage.MsTestRetry();
    }
}
