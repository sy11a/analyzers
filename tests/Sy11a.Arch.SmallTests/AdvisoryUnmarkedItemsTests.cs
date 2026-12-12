using Sy11a.Arch.Cli;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The unmarked items in the Advisory section (0005 step 4, R-031): after the clones and the candidates, and they alone keep the section from the none item.
/// </summary>
public sealed class AdvisoryUnmarkedItemsTests
{
    private static readonly PackItem _unmarked = new("shape/unmarked/T:App.Loose", "- unmarked in shaped layer Domain: Loose");

    [Fact]
    public void Build_PutsTheUnmarkedItemsAfterTheClonesAndTheCandidates()
    {
        CloneRow[] clones = [new("Type 3", 60, 9, "App/A.cs", 1, 9, "App/B.cs", 1, 9)];
        StructuralCandidate[] candidates = [new("T:A", "App/A.cs", "A", "T:B", "App/B.cs", "B", 0.85)];

        PackSection section = AdvisorySectionBuilder.Build(clones, candidates, [_unmarked]);

        Assert.Equal(
            ["clone/App/A.cs:1/App/B.cs:1", "reuse/T:A/T:B", "shape/unmarked/T:App.Loose"],
            section.Items.Select(item => item.Name),
            StringComparer.Ordinal);
    }

    [Fact]
    public void Build_WithOnlyUnmarkedItems_HasNoNoneItem()
    {
        PackSection section = AdvisorySectionBuilder.Build([], [], [_unmarked]);

        PackItem only = Assert.Single(section.Items);
        Assert.Equal("- unmarked in shaped layer Domain: Loose", only.Text, StringComparer.Ordinal);
    }

    [Fact]
    public void Build_WithNothing_IsTheNoneItem()
    {
        PackSection section = AdvisorySectionBuilder.Build([], [], []);

        Assert.Equal("no-advisory-findings", Assert.Single(section.Items).Name, StringComparer.Ordinal);
    }
}
