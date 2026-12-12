using System.Xml.Linq;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The one-package restore project (R-023, 0006 step 4 S3c2): the id and the version are attribute values built as XML, so a
/// crafted value can never escape its attribute, even though WorkspaceProfile.Validate refuses such a value earlier.
/// </summary>
public sealed class RestoreProjectWriterTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-restoreproj-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private XElement Write(string id, string version)
    {
        RestoreProjectWriter.Write(_directory, id, version);
        return XDocument.Load(Path.Combine(_directory, "sy11a-restore.csproj")).Root!;
    }

    [Fact]
    public void TheProject_IsOnePackageDownloadAtTheExactVersion()
    {
        XElement project = Write("Acme.Profile", "1.2.3");

        Assert.Equal("Project", project.Name.LocalName);
        Assert.Equal("Microsoft.NET.Sdk", (string)project.Attribute("Sdk")!);
        Assert.Equal("net11.0", (string)Assert.Single(project.Descendants("TargetFramework")));
        XElement download = Assert.Single(project.Descendants("PackageDownload"));
        Assert.Equal("Acme.Profile", (string)download.Attribute("Include")!);
        Assert.Equal("[1.2.3]", (string)download.Attribute("Version")!);
        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Equal(2, project.Elements().Count());
    }

    [Theory]
    [InlineData("a\"/><Import Project=\"evil.targets\"/><x y=\"", "1.0.0")]
    [InlineData("a<b>&c", "1.0.0")]
    [InlineData("Acme.Profile", "1.0.0]\"/><Import Project=\"evil.targets\"/><x y=\"")]
    [InlineData("$(MSBuildProjectDirectory)'quoted'", "1.0.0")]
    public void XmlMetacharacters_StayLiteralAttributeValues(string id, string version)
    {
        XElement project = Write(id, version);

        XElement download = Assert.Single(project.Descendants("PackageDownload"));
        Assert.Equal(id, (string)download.Attribute("Include")!);
        Assert.Equal("[" + version + "]", (string)download.Attribute("Version")!);
        Assert.Empty(project.Descendants("Import"));
        Assert.Equal(2, project.Elements().Count());
    }

    [Fact]
    public void AStaleProject_IsReplaced()
    {
        File.WriteAllText(Path.Combine(_directory, "sy11a-restore.csproj"), "<Project><Import Project=\"evil.targets\" /></Project>" + new string(' ', 4096));

        XElement project = Write("Acme.Profile", "1.2.3");

        Assert.Empty(project.Descendants("Import"));
        Assert.Equal("Acme.Profile", (string)Assert.Single(project.Descendants("PackageDownload")).Attribute("Include")!);
    }
}
