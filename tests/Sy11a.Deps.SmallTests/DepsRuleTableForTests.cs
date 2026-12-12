using Sy11a.Deps.Rules;
using Sy11a.Gate;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// <c>DepsRuleTable.For</c> (0011 R-002): the rules a report names are those with at least one finding, in table order.
/// </summary>
public sealed class DepsRuleTableForTests
{
    private static Finding Of(string ruleId)
        => new(ruleId, "error", "message", "sdk/10.0.106/", 0, 0, 0, 0, [], []);

    [Fact]
    public void No_finding_names_no_rule()
        => Assert.Empty(DepsRuleTable.For([]));

    [Fact]
    public void Six_findings_of_one_rule_name_that_rule_once()
    {
        Finding[] findings = [.. Enumerable.Repeat(Of("SYV0020"), 6)];

        IReadOnlyList<RuleInfo> rules = DepsRuleTable.For(findings);

        Assert.Equal(["SYV0020"], rules.Select(r => r.Id), StringComparer.Ordinal);
    }

    [Fact]
    public void Rules_come_in_table_order_whatever_the_order_of_the_findings()
    {
        IReadOnlyList<RuleInfo> rules = DepsRuleTable.For([Of("SYV0022"), Of("SYV0020")]);

        Assert.Equal(["SYV0020", "SYV0022"], rules.Select(r => r.Id), StringComparer.Ordinal);
    }

    [Fact]
    public void A_rule_id_the_table_does_not_hold_names_nothing()
        => Assert.Empty(DepsRuleTable.For([Of("SYV9999")]));

    [Fact]
    public void The_rule_ids_are_compared_ordinally()
        => Assert.Empty(DepsRuleTable.For([Of("syv0020")]));

    [Fact]
    public void The_SYV0020_example_names_no_dated_version()
    {
        RuleInfo rule = DepsRuleTable.All.Single(r => string.Equals(r.Id, "SYV0020", StringComparison.Ordinal));

        Assert.Contains("a later patch of the channel lists CVEs", rule.Not, StringComparison.Ordinal);
        Assert.DoesNotContain("10.0.13", rule.Not, StringComparison.Ordinal);
    }
}
