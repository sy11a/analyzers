using Sy11a.Gate.Settings;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The allowPaths entries at work (case 0013 R-032): an entry exempts the paths its glob names from the rules it lists and
/// from nothing else, and keeps every path it exempted for the header. SYO0001 never reaches an exemption through the rule
/// (decision 0015), whatever the entries say.
/// </summary>
public sealed class PathExemptionsTests
{
    private static PathExemptions Of(params SettingAllowPath[] entries) => new(entries);

    [Fact]
    public void None_exempts_nothing_and_lists_no_entry()
    {
        Assert.Empty(PathExemptions.None.Entries);
        Assert.False(PathExemptions.None.IsExempt("fixtures/a.txt", "SYO0002"));
    }

    [Theory]
    [InlineData("fixtures/a.txt", "SYO0002", true)]
    [InlineData("fixtures/deep/b.txt", "SYO0002", true)]
    [InlineData("fixtures/a.txt", "SYO0003", false)]
    [InlineData("other/a.txt", "SYO0002", false)]
    [InlineData("Fixtures/a.txt", "SYO0002", false)]
    [InlineData("fixtures/a.txt", "SYO0001", false)]
    public void An_entry_exempts_the_paths_of_its_glob_from_its_rules_only(string path, string ruleId, bool exempt)
    {
        PathExemptions exemptions = Of(new SettingAllowPath("fixtures/**", ["SYO0002"], "synthetic shapes"));

        Assert.Equal(exempt, exemptions.IsExempt(path, ruleId));
    }

    [Fact]
    public void The_entries_keep_the_glob_the_rules_and_the_reason_in_the_order_of_the_file()
    {
        PathExemptions exemptions = Of(
            new SettingAllowPath("b/**", ["SYO0003"], "second"),
            new SettingAllowPath("a/*.txt", ["SYO0002", "SYO0003"], "first"));

        Assert.Equal(["b/**", "a/*.txt"], exemptions.Entries.Select(static entry => entry.Path), StringComparer.Ordinal);
        Assert.Equal(["SYO0002", "SYO0003"], exemptions.Entries[1].Rules);
        Assert.Equal("second", exemptions.Entries[0].Reason);
        Assert.All(exemptions.Entries, static entry => Assert.Empty(entry.Exempted));
    }

    [Fact]
    public void A_noted_path_is_kept_by_every_entry_that_exempted_it_and_by_no_other()
    {
        PathExemptions exemptions = Of(
            new SettingAllowPath("fixtures/**", ["SYO0002"], "shapes"),
            new SettingAllowPath("**/*.txt", ["SYO0002", "SYO0003"], "texts"),
            new SettingAllowPath("fixtures/**", ["SYO0003"], "addresses"));

        exemptions.Note("fixtures/a.txt", "SYO0002");
        exemptions.Note("docs/b.txt", "SYO0002");
        exemptions.Note("fixtures/c.bin", "SYO0002");

        Assert.Equal(["fixtures/a.txt", "fixtures/c.bin"], exemptions.Entries[0].Exempted);
        Assert.Equal(["fixtures/a.txt", "docs/b.txt"], exemptions.Entries[1].Exempted);
        Assert.Empty(exemptions.Entries[2].Exempted);
    }

    [Fact]
    public void A_note_for_SYO0001_is_kept_by_no_entry_the_settings_can_write()
    {
        PathExemptions exemptions = Of(new SettingAllowPath("**", ["SYO0002", "SYO0003"], "everything"));

        exemptions.Note("a.txt", "SYO0001");

        Assert.False(exemptions.IsExempt("a.txt", "SYO0001"));
        Assert.Empty(exemptions.Entries[0].Exempted);
    }

    [Fact]
    public void A_path_exempted_from_both_shape_rules_by_one_entry_is_listed_once()
    {
        // FAILING UNTIL FIXED: Note keeps the path once per rule the entry exempted it from, so the header's "exempts" line of an
        // entry that names SYO0002 and SYO0003 lists every such file twice (R-032: the scanned files it exempted).
        PathExemptions exemptions = Of(new SettingAllowPath("fixtures/**", ["SYO0002", "SYO0003"], "synthetic shapes"));

        exemptions.Note("fixtures/a.txt", "SYO0002");
        exemptions.Note("fixtures/a.txt", "SYO0003");

        Assert.Equal(["fixtures/a.txt"], exemptions.Entries[0].Exempted);
    }
}
