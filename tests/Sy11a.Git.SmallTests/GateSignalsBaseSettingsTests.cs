using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0106 reads the files the base settings named (0010 R-052, issue 764). The settings of the base are read through the
/// gate's own object reads (issue #975), so the scenarios that read them need a real repository and are large: a process start
/// makes a test large (case 0002 R-025). What is left here is the one case in which the base is not read at all.
/// </summary>
public sealed class GateSignalsBaseSettingsTests
{
    private const string SettingsFile = "sy11a-analyzers.json";

    private const string Other = "policy/other.globalconfig";

    // The object id of a base that is not there: the base is not read, so the id never reaches git.
    private const string AbsentBase = "0123456789abcdef0123456789abcdef01234567";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Unchanged_settings_are_not_read_at_the_base_and_the_head_list_governsAsync()
    {
        // The base would list GlobalConfig; the head lists Other, and only Other changes.
        Dictionary<string, string> files = Files(Other, GlobalConfigOf(("CA1", "none"), ("CA2", "error")), GlobalConfigOf(("CA2", "error")));
        _ = With(files, BaseSha, SettingsFile, SettingsJson(Catalog, GlobalConfig));
        _ = With(files, BaseSha, GlobalConfig, GlobalConfigOf(("CA7", "none")));
        _ = With(files, HeadSha, GlobalConfig, GlobalConfigOf(("CA8", "error")));
        RunContext context = Context(
            "fix: x",
            [Other, GlobalConfig],
            files,
            SignalSettings(globalConfigs: [Other]),
            headFiles: [Catalog, Other, GlobalConfig],
            baseFiles: [Catalog, GlobalConfig, SettingsFile]);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA7", message, StringComparison.Ordinal);
        FakeGitReader git = Assert.IsType<FakeGitReader>(context.Git);
        Assert.DoesNotContain("list:" + BaseSha, git.Reads, StringComparer.Ordinal);
        Assert.DoesNotContain("read:" + BaseSha + ":" + SettingsFile, git.Reads, StringComparer.Ordinal);
    }

    [Fact]
    public async Task The_settings_of_the_base_are_not_read_at_all_when_the_settings_file_did_not_changeAsync()
    {
        // The base is not a commit of any repository here: a read of it would fail closed as the SYG-GIT problem, so the run
        // that is clean is the run that did not read it.
        Dictionary<string, string> files = Files(
            Other,
            GlobalConfigOf(("CA1", "none"), ("CA2", "error")),
            GlobalConfigOf(("CA2", "error")),
            AbsentBase);
        _ = With(files, HeadSha, Other, GlobalConfigOf(("CA2", "error")));
        RunContext context = Context(
            "fix: x",
            [Other],
            files,
            SignalSettings(globalConfigs: [Other]),
            headFiles: [Catalog, Other],
            baseSha: AbsentBase);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Null(outcome.Problem);
        Assert.Contains("drops the none setting of CA1", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }
}
