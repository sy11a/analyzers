using System.Globalization;
using Sy11a.Docs.Rules;
using Sy11a.Gate;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The rule table of <c>sy11a-docs</c> (case 0009 R-140, R-002): the ids SYD0001 to SYD0017, their text, and the rules a report names.
/// </summary>
public sealed class DocsRuleTableTests
{
    private static readonly string[] _tableOrderedIds = ["SYD0002", "SYD0009", "SYD0017"];

    private static readonly string[] _onlySyd0001 = ["SYD0001"];

    private static Finding FindingOf(string ruleId)
        => new(ruleId, "error", "message", "AGENTS.md", 1, 1, 1, 1, [], []);

    private static string[] IdsFor(params string[] ruleIds)
        => [.. DocsRuleTable.For([.. ruleIds.Select(id => FindingOf(id))]).Select(rule => rule.Id)];

    [Fact]
    public void All_HoldsExactlySyd0001ToSyd0017InIdOrder()
    {
        string[] expected = [.. Enumerable.Range(1, 17).Select(n => "SYD" + n.ToString("D4", CultureInfo.InvariantCulture))];

        Assert.Equal(expected, DocsRuleTable.All.Select(rule => rule.Id), StringComparer.Ordinal);
    }

    [Fact]
    public void All_EveryRuleHasATitleAndTheWhyDoNotText()
    {
        foreach (RuleInfo rule in DocsRuleTable.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(rule.Title), rule.Id + " has no title.");
            Assert.False(string.IsNullOrWhiteSpace(rule.Why), rule.Id + " has no why.");
            Assert.False(string.IsNullOrWhiteSpace(rule.Do), rule.Id + " has no do.");
            Assert.False(string.IsNullOrWhiteSpace(rule.Not), rule.Id + " has no not.");
        }
    }

    [Fact]
    public void For_NoFindings_NamesNoRule()
        => Assert.Empty(DocsRuleTable.For([]));

    [Fact]
    public void For_ReturnsTheRulesOfTheFindingsInTableOrderNotFindingOrder()
        => Assert.Equal(_tableOrderedIds, IdsFor("SYD0009", "SYD0002", "SYD0017"), StringComparer.Ordinal);

    [Fact]
    public void For_NamesARuleOnceHoweverManyFindingsItHas()
    {
        IReadOnlyList<RuleInfo> rules = DocsRuleTable.For([FindingOf("SYD0003"), FindingOf("SYD0003"), FindingOf("SYD0003")]);

        RuleInfo rule = Assert.Single(rules);
        Assert.Equal("SYD0003", rule.Id);
    }

    [Fact]
    public void For_IgnoresIdsThatAreNotInTheTable()
        => Assert.Equal(_onlySyd0001, IdsFor("SY-WORKSPACE", "syd0001", "SYD0018", "SYD0001"), StringComparer.Ordinal);

    [Fact]
    public void For_ReturnsTheTableEntriesThemselves()
    {
        RuleInfo rule = Assert.Single(DocsRuleTable.For([FindingOf("SYD0005")]));

        Assert.Same(DocsRuleTable.All.Single(entry => entry.Id is "SYD0005"), rule);
    }
}
