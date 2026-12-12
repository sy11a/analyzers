using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class PreflightChecksTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void PlaywrightBrowsersInstalled_IsFalse_ForMissingRoot()
        => Assert.False(PreflightChecks.PlaywrightBrowsersInstalled(_temp.Combine("missing")));

    [Fact]
    public void PlaywrightBrowsersInstalled_IsFalse_ForEmptyRoot()
        => Assert.False(PreflightChecks.PlaywrightBrowsersInstalled(_temp.Path));

    [Fact]
    public void PlaywrightBrowsersInstalled_IsFalse_ForRootWithOnlyFiles()
    {
        _ = _temp.WriteFile("note.txt", "x");

        Assert.False(PreflightChecks.PlaywrightBrowsersInstalled(_temp.Path));
    }

    [Fact]
    public void PlaywrightBrowsersInstalled_IsTrue_ForRootWithSubdirectory()
    {
        _ = Directory.CreateDirectory(_temp.Combine("chromium-1234"));

        Assert.True(PreflightChecks.PlaywrightBrowsersInstalled(_temp.Path));
    }
}
