using System.Xml.Linq;
using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

public sealed class ToolFailureRulesTests
{
    [Fact]
    public void Ids_AreTheFixedOrderedSet() =>
        Assert.Equal(["AD0001", "CS8032", "CS9057", "CS8784", "CS8785"], ToolFailureRules.Ids);

    [Theory]
    [InlineData("AD0001", true)]
    [InlineData("ad0001", true)]
    [InlineData("cs8785", true)]
    [InlineData("CS8784", true)]
    [InlineData("CS0618", false)]
    [InlineData("", false)]
    public void Contains_IsCaseInsensitive(string id, bool expected) => Assert.Equal(expected, ToolFailureRules.Contains(id));

    [Fact]
    public void Contains_Null_Throws() => _ = Assert.Throws<ArgumentNullException>(() => ToolFailureRules.Contains(null!));

    [Fact]
    public void PackageTargets_PromoteExactlyTheToolFailureIdsToErrors()
    {
        string path = Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "buildTransitive", "Sy11a.Analyzers.targets");
        XDocument targets = XDocument.Load(path);

        XElement element = Assert.Single(targets.Descendants(), e => e.Name.LocalName is "WarningsAsErrors");
        string[] ids =
        [
            .. element.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(entry => !string.Equals(entry, "$(WarningsAsErrors)", StringComparison.Ordinal)),
        ];

        Assert.Equal(ToolFailureRules.Ids.Order(StringComparer.Ordinal), ids.Order(StringComparer.Ordinal));
    }
}
