using Sy11a.Docs.Rules;
using Sy11a.Gate;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// Every rule of the docs table has a kind in the package's rule-kinds.json: the docs gate blocks (case 0009 R-140).
/// </summary>
public sealed class DocsRuleKindsTests
{
    [Fact]
    public void EveryDocsRule_IsAQualityRuleThatBlocks()
    {
        Assert.NotEmpty(DocsRuleTable.All);
        foreach (RuleInfo rule in DocsRuleTable.All)
        {
            Assert.True(RuleKinds.Embedded.TryGet(rule.Id, out RuleKindEntry? entry), rule.Id + " has no kind in src/Sy11a.Analyzers/policy/rule-kinds.json.");
            Assert.Equal(RuleKind.Quality, entry.Kind);
            Assert.Equal(RuleEffect.Block, entry.Effect);
            Assert.Null(entry.Variant);
        }
    }

    [Fact]
    public void NoSydKind_LacksARuleInTheTable()
    {
        string[] inTable = [.. DocsRuleTable.All.Select(rule => rule.Id)];

        string[] orphans = [.. RuleKinds.Embedded.Entries.Select(entry => entry.Id).Where(id => id.StartsWith("SYD", StringComparison.Ordinal) && !inTable.Contains(id, StringComparer.Ordinal))];

        Assert.True(orphans.Length is 0, "kinds for ids that DocsRuleTable lacks: " + string.Join(", ", orphans));
    }
}
