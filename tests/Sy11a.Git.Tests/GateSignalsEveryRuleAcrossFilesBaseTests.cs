using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.Tests;

/// <summary>
/// SYG0106 reads the severity the head gives every rule over all the configured globalconfigs, and the files the base settings
/// named (0010 R-052, #757, #780, #801). The settings of the base are read through the gate's own object reads (issue #975),
/// so the scenarios that read them need a real repository and are large: a process start makes a test large (case 0002 R-025).
/// </summary>
public sealed class GateSignalsEveryRuleAcrossFilesBaseTests : IDisposable
{
    private const string FileA = "policy/a.globalconfig";

    private const string DroppedWarning = "dotnet_diagnostic.CA1234.severity = warning\n";

    private const string AfterDrop = "is_global = true\n";

    private const string SettingsFile = "sy11a-analyzers.json";

    private const string Dropped = "policy/dropped.globalconfig";

    private static readonly string[] _onlyA = [FileA];

    private readonly List<BaseSettingsRepository> _repositories = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Every(string severity) => "dotnet_analyzer_diagnostic.severity = " + severity + "\n";

    public void Dispose()
    {
        foreach (BaseSettingsRepository repository in _repositories)
        {
            repository.Dispose();
        }
    }

    private async Task<BaseSettingsRepository> BaseRepositoryAsync(string baseSettings, params string[] alsoHeld)
    {
        BaseSettingsRepository repository = await BaseSettingsRepository.CreateAsync(baseSettings, [Catalog, .. alsoHeld]);
        _repositories.Add(repository);
        return repository;
    }

    // The base settings list X (which holds the every-rule key at error) and A; the head settings list A only. A drops its warning key.
    private async Task<(RuleOutcome Outcome, FakeGitReader Git, string BaseSha)> CheckDroppedFromSettingsAsync(bool xInTree)
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, Dropped, FileA));
        Dictionary<string, string> files = Files(FileA, DroppedWarning, AfterDrop, repository.BaseSha);
        _ = With(files, repository.BaseSha, Dropped, Every("error"));
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, Dropped, FileA));
        if (xInTree)
        {
            _ = With(files, HeadSha, Dropped, Every("error"));
        }

        string[] headFiles = xInTree ? [Catalog, FileA, Dropped] : [Catalog, FileA];
        RunContext context = Context(
            "fix: x",
            xInTree ? [FileA, SettingsFile] : [FileA, SettingsFile, Dropped],
            files,
            SignalSettings(globalConfigs: _onlyA),
            deleted: xInTree ? null : [Dropped],
            headFiles: headFiles,
            baseFiles: [Catalog, FileA, Dropped, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);
        return (outcome, (FakeGitReader)context.Git!, repository.BaseSha);
    }

    [Fact]
    public async Task An_error_in_a_file_the_head_settings_drop_but_keep_in_the_tree_makes_the_dropped_warning_a_findingAsync()
    {
        (RuleOutcome outcome, _, _) = await CheckDroppedFromSettingsAsync(xInTree: true);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("under error", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_error_in_a_file_the_head_settings_drop_and_the_head_deletes_says_nothingAsync()
    {
        (RuleOutcome outcome, FakeGitReader git, _) = await CheckDroppedFromSettingsAsync(xInTree: false);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);

        // The deleted file is compared as empty, so it is read once at the head (null); the every-rule check does not turn that into an error.
        Assert.Equal(1, git.Reads.Count(read => string.Equals(read, "read:" + HeadSha + ":" + Dropped, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Each_configured_globalconfig_is_read_once_at_the_headAsync()
    {
        (RuleOutcome outcome, FakeGitReader git, string baseSha) = await CheckDroppedFromSettingsAsync(xInTree: true);

        _ = Assert.Single(outcome.Findings);
        Assert.Equal(1, git.Reads.Count(read => string.Equals(read, "read:" + HeadSha + ":" + FileA, StringComparison.Ordinal)));
        Assert.Equal(1, git.Reads.Count(read => string.Equals(read, "read:" + HeadSha + ":" + Dropped, StringComparison.Ordinal)));
        Assert.Equal(1, git.Reads.Count(read => string.Equals(read, "read:" + baseSha + ":" + FileA, StringComparison.Ordinal)));
        Assert.DoesNotContain(git.Reads, read => string.Equals(read, "read:" + baseSha + ":" + Dropped, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_base_text_of_a_catalog_a_rule_kinds_file_and_a_renamed_globalconfig_is_read_onceAsync()
    {
        const string oldConfig = "policy/old.globalconfig";
        BaseSettingsRepository repository = await BaseRepositoryAsync(
            SettingsJsonWithRuleKinds(Catalog, RuleKindsPath, oldConfig),
            RuleKindsPath);
        Dictionary<string, string> files = Files(Catalog, CatalogOf("CA1"), CatalogOf("CA1", "CA2"), repository.BaseSha);
        _ = With(files, repository.BaseSha, RuleKindsPath, RuleKindsOf(("CA1", "warn")));
        _ = With(files, HeadSha, RuleKindsPath, RuleKindsOf(("CA1", "block")));
        _ = With(files, repository.BaseSha, oldConfig, DroppedWarning);
        _ = With(files, HeadSha, FileA, AfterDrop);
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJsonWithRuleKinds(Catalog, RuleKindsPath, oldConfig));
        RunContext context = Context(
            "fix: x",
            [Catalog, RuleKindsPath, oldConfig, FileA, SettingsFile],
            files,
            SignalSettings(globalConfigs: _onlyA, ruleKinds: RuleKindsPath),
            deleted: [oldConfig],
            headFiles: [Catalog, FileA, RuleKindsPath],
            baseFiles: [Catalog, oldConfig, RuleKindsPath, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.NotEmpty(outcome.Findings);
        List<string> reads = ((FakeGitReader)context.Git!).Reads;
        foreach (string path in new[] { Catalog, RuleKindsPath, oldConfig })
        {
            Assert.Equal(1, reads.Count(read => string.Equals(read, "read:" + repository.BaseSha + ":" + path, StringComparison.Ordinal)));
        }
    }
}
