using System.Xml.Linq;

namespace Sy11a.Lint.Report;

// The InjectPackages restore helper (R-023) needs a tiny nuget.config
// written under a temp directory. The XML construction lives in the Report
// namespace because the Cli.Profile layer cannot import System.Xml.Linq
// (architecture.yaml tool-layering rule); the helper is internal to the
// assembly and InjectPackages calls it with the sy11a-feed key it has
// already discovered in the user's NuGet configuration.
//
// When the caller passes a second package id (0006 step 4, R-040), the
// sy11a feed's packageSource mapping gains a second <package pattern="...">
// element with that EXACT id (no wildcard). NuGet's package source mapping
// picks the most specific pattern, so the exact id wins over nuget.org's
// `*`: the profile package can never come from nuget.org.
internal static class NuGetConfigWriter
{
    // Writes a nuget.config next to the temp restore project. Every
    // inheritable section the restore relies on starts with <clear/>, then
    // the two trusted sources are re-added: nuget.org for the four
    // third-party packages, the sy11a GitHub feed for sy11a.analyzers (key
    // from FindSy11aSourceKeyAsync in InjectPackages). The packageSourceMapping
    // routes sy11a.analyzers to the sy11a feed and every other id to
    // nuget.org. fallbackPackageFolders and disabledPackageSources are
    // cleared so a parent nuget.config cannot redirect the restore onto a
    // globalPackagesFolder outside the trust packages root, or disable a
    // trusted source. The <config> section also starts with <clear/> so a
    // parent http_proxy (or any other <config> key, e.g. globalPackagesFolder)
    // cannot route the restore through a proxy or relocate the packages
    // folder - the closest config wins under NuGet's hierarchy, and the
    // temp config is the closest. The residual surface is a parent
    // nuget.config's packageSourceCredentials and credential providers only
    // - those are the known limits R-090 documents (the user's NuGet token
    // still flows through NuGet's normal config hierarchy; parent
    // packageSourceCredentials for any key can substitute the attacker's
    // credentials rather than leak the user's, and the bytes the restore
    // pulls are hash-checked afterwards).
    public static void Write(string projectDir, string sy11aKey, string? sy11aFeedPackageId = null)
    {
        XElement sy11aMapping = new("packageSource",
            new XAttribute("key", sy11aKey),
            new XElement("package", new XAttribute("pattern", TrustedSources.Sy11aAnalyzersPackageId)));
        if (sy11aFeedPackageId is not null)
        {
            sy11aMapping.Add(new XElement("package", new XAttribute("pattern", sy11aFeedPackageId)));
        }

        XElement configElement = new("configuration",
            new XElement("config",
                new XElement("clear")),
            new XElement("packageSources",
                new XElement("clear"),
                new XElement("add",
                    new XAttribute("key", "nuget.org"),
                    new XAttribute("value", TrustedSources.NuGetOrgUrl)),
                new XElement("add",
                    new XAttribute("key", sy11aKey),
                    new XAttribute("value", TrustedSources.Sy11aGitHubUrl))),
            new XElement("packageSourceMapping",
                new XElement("clear"),
                new XElement("packageSource",
                    new XAttribute("key", "nuget.org"),
                    new XElement("package", new XAttribute("pattern", "*"))),
                sy11aMapping),
            new XElement("fallbackPackageFolders",
                new XElement("clear")),
            new XElement("disabledPackageSources",
                new XElement("clear")));
        XDocument document = new(configElement);

        // File.Create (not File.OpenWrite) so a pre-existing file is
        // truncated: a stale nuget.config from a failed earlier run
        // would otherwise still be read.
        using FileStream stream = File.Create(Path.Combine(projectDir, "nuget.config"));
        document.Save(stream);
    }
}
