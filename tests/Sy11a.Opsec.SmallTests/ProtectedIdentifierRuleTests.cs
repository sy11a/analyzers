using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.Settings;
using Sy11a.Opsec.Inputs;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// SYO0001 on one scanned file (case 0013 R-004, R-012, R-013): the path itself at 1:1, the text per line with an honest
/// column, a binary blob at 1:1, one finding per file, line and fragment, and a message that names the list entry only.
/// </summary>
public sealed class ProtectedIdentifierRuleTests
{
    private static readonly ProtectedFragment _vendor = new("zzqvendor", 3);

    private static readonly ProtectedFragment _project = new("zzqproject", 5);

    // One scanned file of a row: the content as text, or as the raw bytes of a binary blob (a NUL in front) or of a UTF-16
    // file (its byte order mark in front), which the scanner hands over undecoded.
    private static ScannedFile FileOf(string path, string shownPath, string kind, string content)
    {
        return kind switch
        {
            "text" => new(path, shownPath, content, Bytes: null),
            "binary" => new(path, shownPath, Text: null, [0x00, 0x01, .. Encoding.UTF8.GetBytes(content), 0x00]),
            "utf16" => new(path, shownPath, Text: null, [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(content)]),
            "latin1" => Latin1FileOf(path, shownPath, content),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no such content kind"),
        };
    }

    // A blob that is not UTF-8 and holds no NUL, read the way the scanner reads it (ScannedBlob): the Latin-1 text for the
    // rules and the raw bytes beside it for the byte scan. Every character of the content is one Latin-1 byte.
    private static ScannedFile Latin1FileOf(string path, string shownPath, string content)
    {
        ScannedBlob blob = ScannedBlob.Of(path, Encoding.Latin1.GetBytes(content));
        Assert.NotNull(blob.Text);
        Assert.NotEmpty(blob.Bytes);
        return new(path, shownPath, blob.Text, blob.Bytes);
    }

    // A finding as a row spells it: line:column:list-entry.
    private static string Spelled(Finding finding)
    {
        const string Prefix = "protected identifier (list entry ";
        Assert.StartsWith(Prefix, finding.Message, StringComparison.Ordinal);
        string entry = finding.Message[Prefix.Length..^1];
        return string.Create(CultureInfo.InvariantCulture, $"{finding.StartLine}:{finding.StartColumn}:{entry}");
    }

    [Fact]
    public void The_rule_is_SYO0001_and_never_exempt()
    {
        ProtectedIdentifierRule rule = new([_vendor]);
        PathExemptions exemptions = new([new SettingAllowPath("**", ["SYO0001", "SYO0002", "SYO0003"], "every rule, everywhere")]);
        ScannedFile file = FileOf("a.txt", "a.txt", "text", "zzqvendor");

        Assert.Equal("SYO0001", rule.Info.Id);
        Assert.True(exemptions.IsExempt("a.txt", "SYO0001"), "the exemptions themselves would hold for the id");
        Assert.False(rule.IsExemptFor(file, exemptions));
    }

    [Theory]
    [InlineData("docs/a.md", "docs/a.md", "text", "nothing here\nzzq vendor\n", "")]
    [InlineData("docs/a.md", "docs/a.md", "text", "first\nsay zzqvendor here\nlast\n", "2:5:3")]
    [InlineData("a.txt", "a.txt", "text", "one\r\ntwo\r\nZZQVENDOR\r\n", "3:1:3")]
    // A fragment twice on one line is one finding, at its first match.
    [InlineData("a.txt", "a.txt", "text", "x zzqvendor zzqVENDOR\nzzqvendor\n", "1:3:3 2:1:3")]
    // Two fragments on one line are one finding each, with their own list entry.
    [InlineData("a.txt", "a.txt", "text", "zzqproject and zzqvendor", "1:16:3 1:1:5")]
    // A full-width hit: the honest column is the start of the line.
    [InlineData("a.txt", "a.txt", "text", "intro\nsee ｚｚｑｖｅｎｄｏｒ\n", "2:1:3")]
    // The path itself, in any case, at 1:1 with the masked path.
    [InlineData("docs/zzqvendor/notes.md", "docs/***/notes.md", "text", "clean text\n", "1:1:3")]
    [InlineData("ZZQVendor.txt", "***.txt", "text", "clean\n", "1:1:3")]
    // The path and line 1 at the same 1:1 are one finding; at another column they are two.
    [InlineData("zzqvendor.txt", "***.txt", "text", "zzqvendor here\n", "1:1:3")]
    [InlineData("zzqvendor.txt", "***.txt", "text", "a zzqvendor\n", "1:1:3 1:3:3")]
    // A binary blob and a UTF-16 file: one finding at 1:1, however often the fragment occurs.
    [InlineData("img/logo.bin", "img/logo.bin", "binary", "ZZQVENDOR\n\nzzqvendor", "1:1:3")]
    [InlineData("notes-utf16.txt", "notes-utf16.txt", "utf16", "line one\nthe ZZQVENDOR line\n", "1:1:3")]
    [InlineData("zzqvendor.bin", "***.bin", "binary", "zzqvendor", "1:1:3")]
    // n6 of the review of #1307: a Latin-1 blob (the 0xE9 of "café" is no UTF-8) is scanned as text and as bytes; an ASCII
    // fragment the text scan found is one finding at its line and column, not a second one at 1:1 from the bytes.
    [InlineData("notes.txt", "notes.txt", "latin1", "caf\u00E9\nsay zzqvendor here\n", "2:5:3")]
    [InlineData("notes.txt", "notes.txt", "latin1", "caf\u00E9 zzqproject\nZZQVENDOR\n", "1:6:5 2:1:3")]
    public void The_findings_of_one_file_are_one_per_position_and_fragment(string path, string shownPath, string kind, string content, string expected)
    {
        List<Finding> findings = [];

        new ProtectedIdentifierRule([_vendor, _project]).Check(FileOf(path, shownPath, kind, content), findings);

        Assert.Equal(expected, string.Join(' ', findings.Select(static finding => Spelled(finding))));
        Assert.All(findings, finding =>
        {
            Assert.Equal("SYO0001", finding.RuleId);
            Assert.Equal("error", finding.Level);
            Assert.Equal(shownPath, finding.Path);
            Assert.Equal((finding.StartLine, finding.StartColumn), (finding.EndLine, finding.EndColumn));
            Assert.Empty(finding.Projects);
            Assert.Empty(finding.TargetFrameworks);
        });
    }

    [Fact]
    public void No_message_of_a_finding_holds_the_fragment_or_the_matched_text()
    {
        List<Finding> findings = [];
        new ProtectedIdentifierRule([_vendor, _project]).Check(FileOf("zzqvendor.txt", "***.txt", "text", "a ZZQVENDOR b\nzzqproject\n"), findings);

        Assert.Equal(3, findings.Count);
        Assert.All(findings, finding =>
        {
            Assert.DoesNotContain("zzq", finding.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("zzq", finding.Path, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void The_rule_table_holds_SYO0001_then_the_two_shape_rules_of_the_shipped_file()
    {
        IReadOnlyList<IOpsecRule> rules = RuleInfoTable.For([_vendor]);

        Assert.Equal(["SYO0001", "SYO0002", "SYO0003"], rules.Select(static rule => rule.Info.Id), StringComparer.Ordinal);
        _ = Assert.IsType<ProtectedIdentifierRule>(rules[0]);
        _ = Assert.IsType<SecretShapeRule>(rules[1]);
        _ = Assert.IsType<EngagementDataRule>(rules[2]);
    }

    [Fact]
    public void A_fragment_only_the_byte_scan_of_a_Latin1_blob_sees_is_still_one_finding_at_1_1()
    {
        // n6: the UTF-8 bytes of "zzqcafé" inside a blob that is not UTF-8 as a whole decode as Latin-1 to "zzqcafÃ©", which
        // the text scan does not match; the byte scan does, and its finding stays.
        ProtectedFragment cafe = new("zzqcaf\u00E9", 7);
        List<Finding> findings = [];

        new ProtectedIdentifierRule([_vendor, cafe]).Check(FileOf("menu.txt", "menu.txt", "latin1", "caf\u00E9 zzqcaf\u00C3\u00A9\n"), findings);

        Assert.Equal("1:1:7", string.Join(' ', findings.Select(static finding => Spelled(finding))));
    }
}
