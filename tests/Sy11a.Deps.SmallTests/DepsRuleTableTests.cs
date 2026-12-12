using Sy11a.Deps.Rules;
using Sy11a.Gate;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The rule table of <c>sy11a-deps</c> (0011 R-080): the three platform rules of milestone 1, in id order, each with the
/// text the report shows.
/// </summary>
public sealed class DepsRuleTableTests
{
    [Fact]
    public void The_table_holds_SYV0020_SYV0021_and_SYV0022_in_id_order()
        => Assert.Equal(["SYV0020", "SYV0021", "SYV0022"], DepsRuleTable.All.Select(rule => rule.Id), StringComparer.Ordinal);

    [Fact]
    public void The_table_holds_the_ids_the_rules_fire_in_order()
    {
        string[] fired = [HostRules.SecurityPatchId, HostRules.EndOfSupportId, TfmRules.EndOfSupportId];
        Assert.Equal(fired, DepsRuleTable.All.Select(rule => rule.Id), StringComparer.Ordinal);
    }

    [Fact]
    public void The_rule_ids_are_unique()
        => Assert.Equal(DepsRuleTable.All.Count, DepsRuleTable.All.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count());

    [Theory]
    [InlineData("SYV0020", "behind a security patch")]
    [InlineData("SYV0021", "past end of support")]
    [InlineData("SYV0022", "targeting a framework past end of support")]
    public void Each_title_names_what_the_rule_finds(string id, string expectedPart)
    {
        RuleInfo rule = DepsRuleTable.All.Single(r => string.Equals(r.Id, id, StringComparison.Ordinal));

        Assert.Contains(expectedPart, rule.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void SYV0020_names_the_deadline_and_KEV_in_its_text()
    {
        RuleInfo rule = DepsRuleTable.All.Single(r => string.Equals(r.Id, "SYV0020", StringComparison.Ordinal));

        Assert.Contains("7 days", rule.Do, StringComparison.Ordinal);
        Assert.Contains("CISA KEV", rule.Do, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_rule_has_a_title_and_a_why_do_and_not_text()
    {
        Assert.NotEmpty(DepsRuleTable.All);
        Assert.All(DepsRuleTable.All, rule =>
        {
            Assert.False(string.IsNullOrWhiteSpace(rule.Title), rule.Id + " has no title");
            Assert.False(string.IsNullOrWhiteSpace(rule.Why), rule.Id + " has no Why");
            Assert.False(string.IsNullOrWhiteSpace(rule.Do), rule.Id + " has no Do");
            Assert.False(string.IsNullOrWhiteSpace(rule.Not), rule.Id + " has no Not");
        });
    }

    [Fact]
    public void Every_id_is_SYV_and_four_digits()
        => Assert.All(DepsRuleTable.All, rule => Assert.Matches("^SYV[0-9]{4}$", rule.Id));
}
