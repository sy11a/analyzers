using System.Xml.Linq;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Keeps the SY-BUILDPROP table in step with the properties the package itself sets.
/// </summary>
public sealed class PackagePropertyTableTests
{
    private static Dictionary<string, string> ReadPackageProperties()
    {
        string path = Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "buildTransitive", "Sy11a.Analyzers.props");
        XDocument document = XDocument.Load(path);
        Dictionary<string, string> properties = [with(StringComparer.Ordinal)];
        foreach (XElement property in document.Descendants().Where(e => e.Parent?.Name.LocalName is "PropertyGroup"))
        {
            properties[property.Name.LocalName] = property.Value.Trim();
        }

        return properties;
    }

    [Fact]
    public void EveryTableEntry_HasTheValueThePackageSets()
    {
        Dictionary<string, string> package = ReadPackageProperties();

        foreach (KeyValuePair<string, string> entry in BuildFileScanner.PackageProperties)
        {
            Assert.True(package.TryGetValue(entry.Key, out string? value), entry.Key + " is not set in Sy11a.Analyzers.props.");
            Assert.Equal(value, entry.Value);
        }
    }

    [Fact]
    public void EveryPackageProperty_IsInTheTable()
    {
        Dictionary<string, string> package = ReadPackageProperties();

        Assert.NotEmpty(package);
        foreach (string name in package.Keys)
        {
            // Policy values are compared with the table; the properties that name the package itself
            // (e.g. Sy11aAnalyzersPackageDir) are never allowed in a build file at all.
            Assert.True(
                BuildFileScanner.PackageProperties.ContainsKey(name) || BuildFileScanner.DisallowedRepoBuildProperties.Contains(name),
                name + " is set in Sy11a.Analyzers.props but SY-BUILDPROP does not check it; add it to BuildFileScanner.PackageProperties or DisallowedRepoBuildProperties.");
        }
    }
}
