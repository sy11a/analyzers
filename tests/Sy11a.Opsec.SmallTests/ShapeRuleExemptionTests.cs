using Sy11a.Gate.Settings;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The exemption question of the two shape rules (case 0013 R-031, R-032): a rule is exempt for a file only where an entry's
/// glob names the path and the entry lists the rule's own id - an entry for the other shape rule exempts nothing here.
/// </summary>
public sealed class ShapeRuleExemptionTests
{
    [Theory]
    [InlineData("SYO0002", "fixtures/**", "SYO0002", "fixtures/keys.txt", true)]
    [InlineData("SYO0002", "fixtures/**", "SYO0002", "src/keys.txt", false)]
    [InlineData("SYO0002", "fixtures/**", "SYO0003", "fixtures/keys.txt", false)]
    [InlineData("SYO0003", "docs/**", "SYO0003", "docs/ranges.md", true)]
    [InlineData("SYO0003", "docs/**", "SYO0003", "src/ranges.md", false)]
    [InlineData("SYO0003", "docs/**", "SYO0002", "docs/ranges.md", false)]
    public void A_shape_rule_is_exempt_only_where_an_entry_names_its_id_and_the_path(string ruleId, string glob, string entryRule, string path, bool exempt)
    {
        IOpsecRule rule = ruleId is "SYO0002" ? ShapeRows.Secrets : ShapeRows.Engagement;
        PathExemptions exemptions = new([new SettingAllowPath(glob, [entryRule], "synthetic values")]);

        Assert.Equal(ruleId, rule.Info.Id);
        Assert.Equal(exempt, rule.IsExemptFor(ShapeRows.Text("x", path), exemptions));
    }
}
