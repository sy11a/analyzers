using System.Xml.Linq;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.TrustedNuGetConfig;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The nuget.config the policy restore writes next to its temp project (R-023): everything inheritable is cleared, only the
/// two trusted sources are re-added, and the source mapping routes the policy package to the sy11a feed alone.
/// </summary>
public sealed class RestoreNuGetConfigTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-restorecfg-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private XElement Write(string key, string? sy11aFeedPackageId = null)
    {
        NuGetConfigWriter.Write(_directory, key, sy11aFeedPackageId);
        return XDocument.Load(Path.Combine(_directory, "nuget.config")).Root!;
    }

    private static string[] Patterns(XElement root, string key)
    {
        XElement source = Assert.Single(Section(root, "packageSourceMapping").Elements("packageSource"), s => (string)s.Attribute("key")! == key);
        return [.. source.Elements("package").Select(p => (string)p.Attribute("pattern")!)];
    }

    [Theory]
    [InlineData("sy11a")]
    [InlineData("my-sy11a")]
    public void TheWholeFile_IsTrustedOnly(string key) => AssertTrustedOnly(Write(key), key);

    [Theory]
    [InlineData("config")]
    [InlineData("packageSources")]
    [InlineData("packageSourceMapping")]
    [InlineData("fallbackPackageFolders")]
    [InlineData("disabledPackageSources")]
    public void EveryInheritableSection_StartsWithClear(string section)
    {
        XElement element = Section(Write("sy11a"), section);

        Assert.Equal("clear", element.Elements().First().Name.LocalName);
    }

    [Fact]
    public void FallbackFoldersAndDisabledSourcesAndConfig_HoldNothingButClear()
    {
        XElement root = Write("sy11a");

        foreach (string name in new[] { "config", "fallbackPackageFolders", "disabledPackageSources" })
        {
            Assert.Equal(["clear"], Section(root, name).Elements().Select(e => e.Name.LocalName), StringComparer.Ordinal);
        }
    }

    [Fact]
    public void PackageSources_AreExactlyTheTwoTrustedUrls()
    {
        XElement sources = Section(Write("sy11a"), "packageSources");

        XElement[] added = [.. sources.Elements("add")];
        Assert.Equal(2, added.Length);
        Assert.Equal(
            [
                ("nuget.org", "https://api.nuget.org/v3/index.json"),
                ("sy11a", "https://nuget.pkg.github.com/sy11a/index.json"),
            ],
            added.Select(a => ((string)a.Attribute("key")!, (string)a.Attribute("value")!)));
    }

    [Fact]
    public void TheSy11aKeyOfTheUsersConfiguration_NamesTheSy11aSource()
    {
        XElement root = Write("my-sy11a");

        XElement[] added = [.. Section(root, "packageSources").Elements("add")];
        Assert.Equal("my-sy11a", (string)added[1].Attribute("key")!, StringComparer.Ordinal);
        Assert.Equal(TrustedSources.Sy11aGitHubUrl, (string)added[1].Attribute("value")!, StringComparer.Ordinal);
        Assert.Equal("nuget.org", (string)added[0].Attribute("key")!, StringComparer.Ordinal);
    }

    [Fact]
    public void SourceMapping_SendsThePolicyPackageToTheSy11aFeedAndEverythingElseToNuGetOrg()
    {
        XElement mapping = Section(Write("sy11a"), "packageSourceMapping");

        XElement[] sources = [.. mapping.Elements("packageSource")];
        Assert.Equal(2, sources.Length);
        XElement nugetOrg = Assert.Single(sources, s => (string)s.Attribute("key")! is "nuget.org");
        XElement sy11a = Assert.Single(sources, s => (string)s.Attribute("key")! is "sy11a");
        Assert.Equal("*", (string)Assert.Single(nugetOrg.Elements("package")).Attribute("pattern")!, StringComparer.Ordinal);
        Assert.Equal("sy11a.analyzers", (string)Assert.Single(sy11a.Elements("package")).Attribute("pattern")!, StringComparer.Ordinal);
    }

    [Fact]
    public void TheConfig_CarriesNoCredentialsProxyOrPackagesFolder()
    {
        XElement root = Write("sy11a");

        Assert.DoesNotContain(root.Elements(), e => e.Name.LocalName is "packageSourceCredentials" or "apikeys" or "activePackageSource");
        Assert.DoesNotContain(root.Descendants("add"), a => (string?)a.Attribute("key") is "globalPackagesFolder" or "http_proxy" or "https_proxy");
    }

    [Fact]
    public void AStaleFile_IsReplaced()
    {
        File.WriteAllText(Path.Combine(_directory, "nuget.config"), "<configuration><packageSources><add key=\"evil\" value=\"http://127.0.0.1:1/\" /></packageSources></configuration>" + new string(' ', 4096));

        XElement root = Write("sy11a");

        Assert.DoesNotContain("evil", root.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, Section(root, "packageSources").Elements("add").Count());
    }

    // 0006 step 4 (R-040): the profile restore maps the profile's EXACT id to the sy11a feed. NuGet's source mapping picks the
    // most specific pattern, so the exact id wins over nuget.org's `*` and a same-named nuget.org package is never used.
    [Theory]
    [InlineData("Acme.Sy11a.Profile")]
    [InlineData("sy11a.profile")]
    public void AProfileId_IsMappedExactlyToTheSy11aFeed(string profileId)
    {
        XElement root = Write("my-sy11a", profileId);

        Assert.Equal([TrustedSources.Sy11aAnalyzersPackageId, profileId], Patterns(root, "my-sy11a"));
        Assert.Equal(["*"], Patterns(root, "nuget.org"));
        Assert.DoesNotContain(Patterns(root, "my-sy11a"), p => p.Contains('*', StringComparison.Ordinal));
    }

    [Fact]
    public void AProfileId_ChangesNothingElseInTheFile()
    {
        XElement withProfile = Write("sy11a", "Acme.Profile");

        foreach (string name in new[] { "config", "fallbackPackageFolders", "disabledPackageSources" })
        {
            Assert.Equal(["clear"], Section(withProfile, name).Elements().Select(e => e.Name.LocalName), StringComparer.Ordinal);
        }

        Assert.Equal(
            [("nuget.org", TrustedSources.NuGetOrgUrl), ("sy11a", TrustedSources.Sy11aGitHubUrl)],
            Section(withProfile, "packageSources").Elements("add").Select(a => ((string)a.Attribute("key")!, (string)a.Attribute("value")!)));
        Assert.DoesNotContain(withProfile.Elements(), e => e.Name.LocalName is "packageSourceCredentials");
    }

    [Fact]
    public void WithoutAProfileId_TheSy11aFeedCarriesThePolicyPackageAlone() =>
        Assert.Equal([TrustedSources.Sy11aAnalyzersPackageId], Patterns(Write("sy11a"), "sy11a"));

    [Fact]
    public void AProfileIdWithXmlMetacharacters_StaysALiteralAttributeValue()
    {
        const string hostile = "a\"/><package pattern=\"*";

        XElement root = Write("sy11a", hostile);

        Assert.Equal([TrustedSources.Sy11aAnalyzersPackageId, hostile], Patterns(root, "sy11a"));
    }
}
