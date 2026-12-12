using Sy11a.Gate.Settings;
using Sy11a.Opsec.Cli;
using Sy11a.Opsec.Inputs;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The header block of a scanned run (case 0013 R-003, R-013, R-032): the mode and the counts, the symbolic-link line only
/// when the scan read link targets, and every allowPaths entry with the paths it exempted or the word that it exempted
/// nothing - every repository text in it masked. The header reads the process-wide mask, so the rows run serially.
/// </summary>
[Collection(ProcessWideSerial.Name)]
public sealed class RunHeaderTests : IDisposable
{
    public void Dispose() => ProtectedText.Register([]);

    private static string Lines(params string[] lines) => string.Concat(lines.Select(static line => line + Environment.NewLine));

    [Theory]
    [InlineData("full", 1, 0, 0, 0, "mode: full|scanned: 1 file|binary (shapes not scanned): 0|gitlinks: 0|list: set")]
    [InlineData("staged", 0, 0, 0, 0, "mode: staged|scanned: 0 files|binary (shapes not scanned): 0|gitlinks: 0|list: set")]
    // The symbolic links get their own line, and only when the scan read link targets.
    [InlineData("staged", 12, 3, 2, 4, "mode: staged|scanned: 12 files|binary (shapes not scanned): 3|gitlinks: 2|list: set|symlinks: 4 (targets scanned)")]
    public void A_scan_without_entries_states_the_mode_and_the_counts(string mode, int scanned, int binary, int gitlinks, int symlinks, string lines)
    {
        string header = RunHeader.Render(new RunFacts(mode, scanned, binary, gitlinks, symlinks, AllowPaths: []));

        Assert.Equal(Lines(lines.Split('|')), header);
    }

    [Fact]
    public void Every_entry_is_listed_with_its_rules_and_reason_and_what_it_exempted()
    {
        PathExemptions exemptions = new([
            new SettingAllowPath("fixtures/**", ["SYO0002", "SYO0003"], "synthetic shapes"),
            new SettingAllowPath("docs/*.md", ["SYO0003"], "documentation ranges"),
        ]);
        exemptions.Note("fixtures/a.txt", "SYO0002");
        exemptions.Note("fixtures/b.txt", "SYO0003");

        string header = RunHeader.Render(new RunFacts("full", Scanned: 2, Binary: 0, Gitlinks: 0, Symlinks: 0, exemptions.Entries));

        Assert.EndsWith(
            Lines(
                "list: set",
                "allowPaths:",
                "- `fixtures/**` (SYO0002, SYO0003): synthetic shapes",
                "    exempts `fixtures/a.txt`, `fixtures/b.txt`",
                "- `docs/*.md` (SYO0003): documentation ranges",
                "    exempts nothing"),
            header,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_glob_the_reason_and_the_exempted_paths_are_masked()
    {
        ProtectedText.Register([new ProtectedFragment("zzqvendor", 1)]);
        PathExemptions exemptions = new([new SettingAllowPath("zzqvendor/**", ["SYO0002"], "tokens of ZZQVendor")]);
        exemptions.Note("zzqvendor/keys.txt", "SYO0002");

        string header = RunHeader.Render(new RunFacts("full", Scanned: 1, Binary: 0, Gitlinks: 0, Symlinks: 0, exemptions.Entries));

        Assert.DoesNotContain("zzqvendor", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("- `***/**` (SYO0002): tokens of \\*\\*\\*", header, StringComparison.Ordinal);
        Assert.Contains("    exempts `***/keys.txt`", header, StringComparison.Ordinal);
    }
}
