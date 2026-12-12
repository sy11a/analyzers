using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The jscpd pin (0004 R-044, S-4): the version, the eight platform rows and the asset URL.
/// </summary>
public sealed class JscpdPolicyTests
{
    private static IReadOnlyList<JscpdPlatform> Platforms() => JscpdPolicy.Platforms;

    private static bool IsLowercaseHex(string value) => value.All(static c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    [Fact]
    public void Version_IsTheApprovedPin()
        => Assert.Equal("5.4.1", JscpdPolicy.Version);

    [Fact]
    public void MinTokens_IsThePinnedFifty()
        => Assert.Equal(50, JscpdPolicy.MinTokens);

    [Fact]
    public void ReleaseBase_IsTheGitHubReleaseOfThePinnedVersion()
        => Assert.Equal("https://github.com/kucherenko/jscpd/releases/download/v5.4.1", JscpdPolicy.ReleaseBase);

    [Fact]
    public void Platforms_AreEightDistinctRowsOfTheSupportedTargets()
    {
        IReadOnlyList<JscpdPlatform> platforms = Platforms();

        Assert.Equal(8, platforms.Count);
        Assert.Equal(
            ["linux-arm64-gnu", "linux-arm64-musl", "linux-x64-gnu", "linux-x64-musl", "osx-arm64", "osx-x64", "win-arm64", "win-x64"],
            platforms.Select(static p => p.Id).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.Equal(8, platforms.Select(static p => p.Asset).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Platforms_EveryRowHasSixtyFourHexHashesAndTheExecutableOfItsOperatingSystem()
    {
        Assert.All(Platforms(), platform =>
        {
            Assert.Equal(64, platform.TarballSha256.Length);
            Assert.Equal(64, platform.ExecutableSha256.Length);
            Assert.True(IsLowercaseHex(platform.TarballSha256), platform.Id);
            Assert.True(IsLowercaseHex(platform.ExecutableSha256), platform.Id);
            Assert.False(string.Equals(platform.TarballSha256, platform.ExecutableSha256, StringComparison.Ordinal), platform.Id);
            Assert.EndsWith(".tar.gz", platform.Asset, StringComparison.Ordinal);
            Assert.StartsWith("jscpd-", platform.Asset, StringComparison.Ordinal);
            Assert.Equal(platform.Id.StartsWith("win-", StringComparison.Ordinal) ? "jscpd.exe" : "jscpd", platform.Executable);
        });
    }

    [Fact]
    public void DownloadUrl_IsTheReleaseBaseSlashTheAsset()
    {
        Assert.All(Platforms(), platform => Assert.Equal(JscpdPolicy.ReleaseBase + "/" + platform.Asset, JscpdPolicy.DownloadUrl(platform)));
        Assert.Equal(
            "https://github.com/kucherenko/jscpd/releases/download/v5.4.1/jscpd-linux-x64-gnu.tar.gz",
            JscpdPolicy.DownloadUrl(Assert.Single(Platforms(), static p => p.Id is "linux-x64-gnu")));
    }

    [Fact]
    public void ResolvePlatform_ReturnsARowOfTheTableOrNothing()
    {
        JscpdPlatform? platform = JscpdPolicy.ResolvePlatform();

        Assert.True(platform is null || Platforms().Contains(platform));
    }
}
