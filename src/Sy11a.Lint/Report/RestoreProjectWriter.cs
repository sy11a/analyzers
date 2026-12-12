using System.Xml.Linq;

namespace Sy11a.Lint.Report;

// The InjectPackages restore helper (R-023) writes a one-package SDK
// project next to the temp nuget.config so `dotnet restore` has
// something to act on. The XML construction lives in the Report
// namespace because the Cli.Profile layer cannot import System.Xml.Linq
// (architecture.yaml tool-layering rule); the helper is internal to the
// assembly and InjectPackages calls it with the package id and version
// the restore is for, just like NuGetConfigWriter.
//
// The project is the minimal shape `dotnet restore` needs for a single
// PackageDownload: the SDK project root, a TargetFramework, and one
// `<PackageDownload Include="<id>" Version="[<version>]" />` item. No
// transitive references, no PackageReference, no compile assets.
//
// S3c2: the project is built with XElement/XAttribute - the include and
// version are attribute values, never raw interpolated text - so a
// crafted id or version cannot escape its attribute and inject MSBuild
// XML into the restore project the gate runs.
internal static class RestoreProjectWriter
{
    // Writes `sy11a-restore.csproj` next to the temp nuget.config. Uses
    // XDocument.Save(stream): the same call NuGetConfigWriter uses, so a
    // pre-existing file from a failed earlier restore is truncated and a
    // stale project from the same directory does not survive. The
    // produced file is the XML the original string-interpolation path
    // emitted (same `Sdk="Microsoft.NET.Sdk"` attribute, same Target
    // Framework, same PackageDownload item), only the construction has
    // moved to XML primitives.
    public static void Write(string projectDir, string packageId, string packageVersion)
    {
        XElement itemGroup = new("ItemGroup",
            new XElement("PackageDownload",
                new XAttribute("Include", packageId),
                new XAttribute("Version", "[" + packageVersion + "]")));
        XElement propertyGroup = new("PropertyGroup",
            new XElement("TargetFramework", "net11.0"));
        XElement project = new("Project",
            new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            propertyGroup,
            itemGroup);
        XDocument document = new(project);

        // File.Create (not File.OpenWrite) so a pre-existing file from a
        // failed earlier run is truncated: a stale project from this
        // directory would otherwise still be read.
        using FileStream stream = File.Create(Path.Combine(projectDir, "sy11a-restore.csproj"));
        document.Save(stream);
    }
}
