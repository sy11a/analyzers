namespace Sy11a.Gate.Tests;

public sealed class HostPackagesRootParseTests
{
    [Theory]
    [InlineData("global-packages: /x/y\r\n", "/x/y")]
    [InlineData("info line\r\nglobal-packages: /x/y\r\nhttp-cache: /z\r\n", "/x/y")]
    [InlineData("GLOBAL-PACKAGES:   /x/y  ", "/x/y")]
    [InlineData("no colon here\nglobal-packages: /x/y", "/x/y")]
    [InlineData("global-packages:\nglobal-packages: /later", "/later")]
    [InlineData("http-cache: /z\n", null)]
    [InlineData("global-packages /x/y\n", null)]
    [InlineData("global-packages:\n", null)]
    [InlineData("global-packages:   \r\n", null)]
    [InlineData("", null)]
    [InlineData("info : global-packages: /x", null)]
    public void ParseGlobalPackagesLine_ReadsTheValueOfTheGlobalPackagesKey(string output, string? expected)
        => Assert.Equal(expected, HostPackagesRoot.ParseGlobalPackagesLine(output));
}
