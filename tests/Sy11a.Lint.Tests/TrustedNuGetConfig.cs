using System.Xml.Linq;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The checks on a restore nuget.config that RestoreNuGetConfigTests and InjectPackagesRestoreTests share.
/// </summary>
internal static class TrustedNuGetConfig
{
    internal static XElement Section(XElement root, string name)
        => Assert.Single(root.Elements(), e => e.Name.LocalName == name);

    /// <summary>
    /// Everything the restore's nuget.config must be, whoever wrote it: cleared sections, the two trusted URLs, the mapping.
    /// </summary>
    internal static void AssertTrustedOnly(XElement root, string sy11aKey)
    {
        foreach (string name in new[] { "config", "packageSources", "packageSourceMapping", "fallbackPackageFolders", "disabledPackageSources" })
        {
            Assert.Equal("clear", Section(root, name).Elements().First().Name.LocalName);
        }

        foreach (string name in new[] { "config", "fallbackPackageFolders", "disabledPackageSources" })
        {
            _ = Assert.Single(Section(root, name).Elements());
        }

        Assert.Equal(
            [("nuget.org", TrustedSources.NuGetOrgUrl), (sy11aKey, TrustedSources.Sy11aGitHubUrl)],
            Section(root, "packageSources").Elements("add").Select(a => ((string)a.Attribute("key")!, (string)a.Attribute("value")!)));
        XElement[] mapped = [.. Section(root, "packageSourceMapping").Elements("packageSource")];
        Assert.Equal(
            [("nuget.org", "*"), (sy11aKey, TrustedSources.Sy11aAnalyzersPackageId)],
            mapped.Select(s => ((string)s.Attribute("key")!, (string)Assert.Single(s.Elements("package")).Attribute("pattern")!)));
        Assert.DoesNotContain(root.Elements(), e => e.Name.LocalName is "packageSourceCredentials");
    }
}
