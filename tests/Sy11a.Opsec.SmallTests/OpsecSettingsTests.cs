using Sy11a.Gate.Settings;
using Sy11a.Opsec.Cli;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The <c>opsec</c> section of the settings file (case 0013 R-030, R-031): <c>allowPaths</c> entries of a glob, the shape
/// rules they exempt and a reason, read strictly (decision 0010) - every refusal is one SY-SETTINGS problem and no entry at
/// all. The view of the repository is in memory.
/// </summary>
public sealed class OpsecSettingsTests
{
    internal sealed class MemoryRepository(string? text) : ISettingsRepository
    {
        public string? ReadSettingsFile() => text;

        public bool Exists(string repositoryPath) => false;
    }

    internal static string FileWith(string opsec) => "{\"schemaVersion\":1,\"opsec\":" + opsec + "}";

    private static OpsecSettings.Outcome Load(string? text) => OpsecSettings.Load(new MemoryRepository(text));

    private static string ProblemOf(string opsec)
    {
        OpsecSettings.Outcome outcome = Load(FileWith(opsec));

        Assert.Null(outcome.Entries);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SY-SETTINGS", outcome.Problem.Id);
        return outcome.Problem.Message;
    }

    [Fact]
    public void No_file_gives_no_entry()
    {
        OpsecSettings.Outcome outcome = Load(text: null);

        Assert.Null(outcome.Problem);
        Assert.Empty(outcome.Entries!);
    }

    [Fact]
    public void A_file_without_the_section_gives_no_entry()
    {
        OpsecSettings.Outcome outcome = Load("{\"schemaVersion\":1}");

        Assert.Null(outcome.Problem);
        Assert.Empty(outcome.Entries!);
    }

    [Fact]
    public void The_entries_are_read_in_the_order_of_the_file()
    {
        OpsecSettings.Outcome outcome = Load(FileWith(
            """{"allowPaths":[{"path":"fixtures/**","rules":["SYO0002"],"reason":"synthetic tokens"},{"reason":"documentation ranges","rules":["SYO0003","SYO0002"],"path":"docs/*.md"}]}"""));

        Assert.Null(outcome.Problem);
        Assert.Equal(2, outcome.Entries!.Count);
        Assert.Equal("fixtures/**", outcome.Entries[0].Path);
        Assert.Equal(["SYO0002"], outcome.Entries[0].Rules);
        Assert.Equal("synthetic tokens", outcome.Entries[0].Reason);
        Assert.Equal("docs/*.md", outcome.Entries[1].Path);
        Assert.Equal(["SYO0003", "SYO0002"], outcome.Entries[1].Rules);
        Assert.Equal("documentation ranges", outcome.Entries[1].Reason);
    }

    [Fact]
    public void An_empty_list_gives_no_entry()
    {
        OpsecSettings.Outcome outcome = Load(FileWith("""{"allowPaths":[]}"""));

        Assert.Null(outcome.Problem);
        Assert.Empty(outcome.Entries!);
    }

    [Fact]
    public void An_entry_that_names_SYO0001_is_refused_naming_decision_0015()
    {
        string message = ProblemOf("""{"allowPaths":[{"path":"a/**","rules":["SYO0002","SYO0001"],"reason":"no"}]}""");

        Assert.Contains("opsec.allowPaths[0].rules", message, StringComparison.Ordinal);
        Assert.Contains("SYO0001, which can never be allowlisted (decision 0015)", message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_second_entry_is_named_by_its_index()
    {
        string message = ProblemOf(
            """{"allowPaths":[{"path":"a/**","rules":["SYO0002"],"reason":"ok"},{"path":"b/**","rules":["SYO0001"],"reason":"no"}]}""");

        Assert.Contains("opsec.allowPaths[1].rules", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SYO0004")]
    [InlineData("syo0002")]
    [InlineData("SYG0001")]
    public void An_unknown_rule_id_is_refused(string rule)
    {
        string message = ProblemOf("{\"allowPaths\":[{\"path\":\"a/**\",\"rules\":[\"" + rule + "\"],\"reason\":\"r\"}]}");

        Assert.Contains("'" + rule + "', which is no rule of the opsec gate", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_rule_list_is_refused()
    {
        string message = ProblemOf("""{"allowPaths":[{"path":"a/**","rules":[],"reason":"r"}]}""");

        Assert.Contains("opsec.allowPaths[0].rules' is empty", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("\"\\t\"")]
    public void An_empty_reason_is_refused(string reason)
    {
        string message = ProblemOf("{\"allowPaths\":[{\"path\":\"a/**\",\"rules\":[\"SYO0002\"],\"reason\":" + reason + "}]}");

        Assert.Contains("The 'reason' of the entry 'allowPaths[0]' must not be empty.", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/abs/**", "must not be rooted")]
    [InlineData("a\\\\b", "'/' as its separator")]
    [InlineData("a/../b", "'.' or '..' segment")]
    [InlineData("c:/x", "':'")]
    [InlineData("a//b", "empty segment")]
    [InlineData("a./b", "ends with a dot")]
    [InlineData("", "must not be empty")]
    public void A_glob_that_does_not_parse_is_refused(string glob, string reason)
    {
        string message = ProblemOf("{\"allowPaths\":[{\"path\":\"" + glob + "\",\"rules\":[\"SYO0002\"],\"reason\":\"r\"}]}");

        Assert.Contains("The 'path' of the entry 'allowPaths[0]'", message, StringComparison.Ordinal);
        Assert.Contains(reason, message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_key_of_an_entry_is_refused()
    {
        string message = ProblemOf("""{"allowPaths":[{"path":"a/**","rules":["SYO0002"],"reason":"r","until":"later"}]}""");

        Assert.Contains("The key 'until' of the entry 'allowPaths[0]' is unknown", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_key_of_the_section_is_refused()
    {
        string message = ProblemOf("""{"allowPaths":[],"allowpaths":[]}""");

        Assert.Contains("allowpaths", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"rules":["SYO0002"],"reason":"r"}""")]
    [InlineData("""{"path":"a/**","reason":"r"}""")]
    [InlineData("""{"path":"a/**","rules":["SYO0002"]}""")]
    public void An_entry_without_one_of_its_three_members_is_refused(string entry)
    {
        string message = ProblemOf("{\"allowPaths\":[" + entry + "]}");

        Assert.Contains("must give 'path', 'rules' and 'reason'", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"allowPaths":"fixtures/**"}""", "must be an array of allow entries")]
    [InlineData("""{"allowPaths":{"path":"a"}}""", "must be an array of allow entries")]
    [InlineData("""{"allowPaths":["fixtures/**"]}""", "must be an object of 'path', 'rules' and 'reason'")]
    [InlineData("""{"allowPaths":[{"path":5,"rules":["SYO0002"],"reason":"r"}]}""", "The 'path' of the entry 'allowPaths[0]' must be a string.")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":"SYO0002","reason":"r"}]}""", "must be an array of rule ids")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":[2],"reason":"r"}]}""", "must hold non-empty strings")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":[""],"reason":"r"}]}""", "must hold non-empty strings")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":["SYO0002"],"reason":7}]}""", "The 'reason' of the entry 'allowPaths[0]' must be a string.")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":["SYO0002"],"reason":null}]}""", "The 'reason' of the entry 'allowPaths[0]' must be a string.")]
    public void A_member_of_the_wrong_type_is_refused(string opsec, string expected)
    {
        string message = ProblemOf(opsec);

        Assert.Contains(expected, message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_section_that_is_no_object_is_refused()
    {
        OpsecSettings.Outcome outcome = Load(FileWith("[]"));

        Assert.Null(outcome.Entries);
        Assert.Equal("SY-SETTINGS", outcome.Problem!.Id);
    }

    [Fact]
    public void A_refusal_message_is_one_line()
    {
        string message = ProblemOf("{\"allowPaths\":[{\"path\":\"a/**\",\"rules\":[\"SYO\\n0002\"],\"reason\":\"r\"}]}");

        Assert.DoesNotContain('\n', message);
        Assert.DoesNotContain('\r', message);
    }

    [Fact]
    public void The_section_is_named_opsec_and_declares_allowPaths_alone()
    {
        Assert.Equal("opsec", OpsecSettings.Section.Name);
        SettingDeclaration key = Assert.Single(OpsecSettings.Section.Keys);
        Assert.Equal("allowPaths", key.Key);
        _ = Assert.IsType<AllowPathsSetting>(key);
    }

    [Fact]
    public void The_opsec_section_is_a_known_section_of_the_settings_file()
        => Assert.Contains("opsec", SettingsFile.KnownSections, StringComparer.Ordinal);
}
