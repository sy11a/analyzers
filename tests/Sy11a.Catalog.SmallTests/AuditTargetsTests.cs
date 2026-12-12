using System.Xml.Linq;
using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.SmallTests;

public sealed class AuditTargetsTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Generated_targets_add_the_globalconfig_as_EditorConfigFiles_only()
    {
        string targetsPath = _temp.Combine("audit.targets");
        string globalconfigPath = _temp.Combine("audit.globalconfig");

        AuditBuildFiles.WriteAuditTargets(targetsPath, [with(StringComparer.Ordinal)], [], globalconfigPath);

        List<XElement> items = [.. XDocument.Load(targetsPath).Descendants("ItemGroup").Elements()];
        XElement editorConfig = Assert.Single(items, e => e.Name.LocalName is "EditorConfigFiles");
        Assert.Equal(globalconfigPath, (string?)editorConfig.Attribute("Include"));
        Assert.DoesNotContain(items, e => e.Name.LocalName is "GlobalAnalyzerConfigFiles");
    }

    [Fact]
    public void Test_config_is_added_only_inside_the_test_project_target()
    {
        string targetsPath = _temp.Combine("audit.targets");
        string productionPath = _temp.Combine("audit.policy.globalconfig");
        string testPath = _temp.Combine("audit.policy.test.globalconfig");

        AuditBuildFiles.WriteAuditTargetsWithTestConfig(
            targetsPath, [with(StringComparer.Ordinal)], [], productionPath, testPath);

        XElement project = XDocument.Load(targetsPath).Root!;
        List<XElement> topLevel = [.. project.Elements("ItemGroup").Elements()];
        XElement production = Assert.Single(topLevel, e => e.Name.LocalName is "EditorConfigFiles");
        Assert.Equal(productionPath, (string?)production.Attribute("Include"));

        XElement target = Assert.Single(
            project.Elements("Target"), t => (string?)t.Attribute("Name") is "Sy11aAuditAddTestProjectsGlobalConfig");
        string? condition = (string?)target.Attribute("Condition");
        Assert.Contains("IsTestProject", condition, StringComparison.Ordinal);
        Assert.Contains("IsTestingPlatformApplication", condition, StringComparison.Ordinal);
        XElement inTarget = Assert.Single(target.Descendants("EditorConfigFiles"));
        Assert.Equal(testPath, (string?)inTarget.Attribute("Include"));

        List<XElement> all = [.. project.Descendants()];
        Assert.Equal(2, all.Count(e => e.Name.LocalName is "EditorConfigFiles"));
        _ = Assert.Single(all, e => (string?)e.Attribute("Include") == testPath);
        Assert.DoesNotContain(all, e => e.Name.LocalName is "GlobalAnalyzerConfigFiles");
    }
}
