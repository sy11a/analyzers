using System.Xml.Linq;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Decision 8 of plan-step7: the assemblies the MSBuild-loaded build logger pulls in must not bring Roslyn or YamlDotNet.
/// </summary>
public sealed class GateProjectReferencesTests
{
    [Fact]
    public void GateProject_HasNoPackageReferenceAtAll()
    {
        XDocument project = Load("src/Sy11a.Gate/Sy11a.Gate.csproj");

        Assert.Empty(project.Descendants("PackageReference"));
    }

    [Fact]
    // Microsoft.Build.Framework 18.x depends on Microsoft.NET.StringTools; both are contracts MSBuild itself loads, so neither
    // may ship a runtime copy next to the logger, and neither flows on to the logger's consumers.
    public void BuildLoggerProject_ReferencesOnlyTheMsBuildContractPackagesWithoutTheirRuntimeAssets()
    {
        XDocument project = Load("src/Sy11a.Gate.BuildLogger/Sy11a.Gate.BuildLogger.csproj");

        XElement[] references = [.. project.Descendants("PackageReference")];
        Assert.Equal<string?>(
            ["Microsoft.Build.Framework", "Microsoft.NET.StringTools"],
            [.. references.Select(static r => (string?)r.Attribute("Include")).Order(StringComparer.Ordinal)],
            StringComparer.Ordinal);
        Assert.All(references, static r =>
        {
            Assert.Equal("runtime", (string?)r.Attribute("ExcludeAssets"));
            Assert.Equal("all", (string?)r.Attribute("PrivateAssets"));
        });
    }

    [Fact]
    public void BuildLoggerProject_ReferencesNoProjectButSyGate()
    {
        XDocument project = Load("src/Sy11a.Gate.BuildLogger/Sy11a.Gate.BuildLogger.csproj");

        XElement reference = Assert.Single(project.Descendants("ProjectReference"));
        Assert.EndsWith("Sy11a.Gate.csproj", (string?)reference.Attribute("Include"), StringComparison.Ordinal);
        Assert.Empty(Load("src/Sy11a.Gate/Sy11a.Gate.csproj").Descendants("ProjectReference"));
    }

    // #452 item 7: the logger dll reaches the lint's output, and so the packed tool, once: through the MsbuildEvidence
    // reference (which needs its types). A second, Content-typed reference to the logger project would copy it again.
    [Fact]
    public void LintProject_ReachesTheBuildLoggerOnlyThroughMsbuildEvidence()
    {
        string[] lintReferences = [.. Load("src/Sy11a.Lint/Sy11a.Lint.csproj").Descendants("ProjectReference").Select(static r => (string?)r.Attribute("Include") ?? string.Empty)];
        string[] replayReferences = [.. Load("src/Sy11a.Gate.MsbuildEvidence/Sy11a.Gate.MsbuildEvidence.csproj").Descendants("ProjectReference").Select(static r => (string?)r.Attribute("Include") ?? string.Empty)];

        Assert.DoesNotContain(lintReferences, static r => r.EndsWith("Sy11a.Gate.BuildLogger.csproj", StringComparison.Ordinal));
        Assert.Contains(lintReferences, static r => r.EndsWith("Sy11a.Gate.MsbuildEvidence.csproj", StringComparison.Ordinal));
        Assert.Contains(replayReferences, static r => r.EndsWith("Sy11a.Gate.BuildLogger.csproj", StringComparison.Ordinal));
    }

    private static XDocument Load(string relativePath)
        => XDocument.Load(Path.Combine(RepositoryRoot.Find(), relativePath));
}
