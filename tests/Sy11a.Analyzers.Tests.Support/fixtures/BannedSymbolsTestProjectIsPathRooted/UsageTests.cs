using Xunit;

[assembly: CLSCompliant(false)]

namespace BannedSymbolsTestProjectIsPathRooted;

public sealed class UsageTests
{
    [Fact]
    public void RootedPath_IsRooted() => Assert.True(Path.IsPathRooted(Path.GetTempPath()));
}
