using Sy11a.Gate;
using Sy11a.Gate.Variants;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

// #575 item 3: the habit warning's rule id is the rule that would have reported the deviating variant, taken from the
// `reports` lists in rule-kinds.json; with no single such rule the family id stands in and the message says so.
public sealed class ProfileHabitWarningRuleIdTests
{
    private const string Kinds = /*lang=json,strict*/ """
        [
          {"id":"IDE0007","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r","reports":["explicit"]},
          {"id":"IDE0008","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r","reports":["var"]},
          {"id":"IDE0011","kind":"consistency","effect":"warn","variant":"braces","reason":"r","reports":["omitted"]},
          {"id":"IDE0161","kind":"consistency","effect":"warn","variant":"namespace-style","reason":"r","reports":["block-scoped"]},
          {"id":"RCS1002","kind":"consistency","effect":"warn","variant":"braces","reason":"r","reports":["always"]},
          {"id":"RCS1004","kind":"consistency","effect":"warn","variant":"braces","reason":"r","reports":["always"]}
        ]
        """;

    private static readonly RuleKinds _kinds = RuleKinds.Parse(Kinds);

    [Theory]
    [InlineData("var-vs-explicit", "var", "explicit", "IDE0007")]
    [InlineData("var-vs-explicit", "explicit", "var", "IDE0008")]
    [InlineData("braces", "always", "omitted", "IDE0011")]
    [InlineData("namespace-style", "file-scoped", "block-scoped", "IDE0161")]
    public void ADeviationOneRuleReports_TakesThatRulesId(string family, string fileVariant, string deviating, string expected)
    {
        ProfileFinding warning = Assert.Single(Warnings(family, fileVariant, deviating));

        Assert.Equal(expected, warning.RuleId);
        Assert.DoesNotContain("no single rule", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("braces", "omitted", "always")]
    [InlineData("namespace-style", "block-scoped", "file-scoped")]
    [InlineData("unlisted-family", "a", "b")]
    public void ADeviationNoSingleRuleReports_KeepsTheFamilyId_AndSaysSo(string family, string fileVariant, string deviating)
    {
        ProfileFinding warning = Assert.Single(Warnings(family, fileVariant, deviating));

        Assert.Equal(family, warning.RuleId);
        Assert.EndsWith(
            "(no single rule reports " + deviating + ", so the family id stands in for the rule id)",
            warning.Message,
            StringComparison.Ordinal);
        Assert.Equal(("consistency", "warn", "warning"), (warning.Kind, warning.Effect, warning.Level));
    }

    // The shipped file: every `reports` entry names a family with a counter and variants that counter counts, so a
    // renamed variant cannot leave a rule reporting nothing.
    [Fact]
    public void TheShippedReportsLists_NameOnlyVariantsTheirFamilysCounterCounts()
    {
        List<RuleKindEntry> withReports = [.. RuleKinds.Embedded.Entries.Where(static e => e.Reports is not null)];

        Assert.NotEmpty(withReports);
        foreach (RuleKindEntry entry in withReports)
        {
            VariantCounter counter = Assert.Single(VariantCounters.All, c => string.Equals(c.Family, entry.Variant, StringComparison.Ordinal));
            Assert.All(entry.Reports!, variant => Assert.Contains(variant, counter.Variants, StringComparer.Ordinal));
        }
    }

    private static List<ProfileFinding> Warnings(string family, string fileVariant, string deviating)
    {
        FileHabitFamily habit = new(
            family,
            ["IDE0007"],
            "IDE0007",
            fileVariant,
            0.9,
            [],
            [new FileHabitDeviation(deviating, new HabitSpan(3, 5, 3, 9))]);
        return ProfileHabitStep.ToWarnings("App/x.cs", [habit], _kinds);
    }
}
