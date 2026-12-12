using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.Tests;

/// <summary>
/// SYG0106 and the rule-kinds file named in <c>gateSignals.ruleKinds</c> (0010 R-052, spec C-6), where the file moves and the
/// settings of the base name its old path. The settings of the base are read through the gate's own object reads (issue #975),
/// so the scenarios that read them need a real repository and are large: a process start makes a test large (case 0002 R-025).
/// </summary>
public sealed class GateSignalsRuleKindsBaseTests : IDisposable
{
    private const string OldKinds = "policy/old-rule-kinds.json";

    private const string SettingsFile = "sy11a-analyzers.json";

    private readonly List<BaseSettingsRepository> _repositories = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string[] HeadFiles => [Catalog, GlobalConfig, RuleKindsPath];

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

    private static void AssertProblem(RuleOutcome outcome, string path, string revision)
    {
        Assert.Empty(outcome.Findings);
        ToolProblem problem = Assert.IsType<ToolProblem>(outcome.Problem);
        Assert.Equal("SYG-CATALOG", problem.Id);
        Assert.Contains(path, problem.Message, StringComparison.Ordinal);
        Assert.Contains(revision, problem.Message, StringComparison.Ordinal);
    }

    // The rule-kinds file moves from OldKinds to RuleKindsPath, and the base settings name the old path.
    private static RunContext Rename(BaseSettingsRepository repository, string baseText, string headText)
    {
        Dictionary<string, string> files = Files(OldKinds, baseText, headText: null, repository.BaseSha);
        _ = With(files, HeadSha, RuleKindsPath, headText);
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJsonWithRuleKinds(Catalog, OldKinds, GlobalConfig));
        return Context(
            "fix: x",
            [OldKinds, RuleKindsPath, SettingsFile],
            files,
            SignalSettings(ruleKinds: RuleKindsPath),
            deleted: [OldKinds],
            headFiles: HeadFiles,
            baseFiles: [Catalog, GlobalConfig, OldKinds, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);
    }

    [Fact]
    public async Task A_renamed_rule_kinds_file_is_compared_as_one_file_and_names_only_the_new_blockAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJsonWithRuleKinds(Catalog, OldKinds, GlobalConfig), OldKinds);
        RunContext context = Rename(repository, RuleKindsOf(("CA1", "warn"), ("CA2", "warn")), RuleKindsOf(("CA1", "block"), ("CA2", "warn")));

        string message = Assert.Single((await new GateSignalsRule().CheckAsync(context, Token)).Findings).Message;

        Assert.Contains("blocks CA1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA2", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pure_rename_of_the_rule_kinds_file_is_cleanAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJsonWithRuleKinds(Catalog, OldKinds, GlobalConfig), OldKinds);
        string text = RuleKindsOf(("CA1", "warn"), ("CA2", "block"));
        RunContext context = Rename(repository, text, text);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_broken_base_under_a_rename_names_the_base_pathAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJsonWithRuleKinds(Catalog, OldKinds, GlobalConfig), OldKinds);
        RunContext context = Rename(repository, "{ not json", RuleKindsOf(("CA1", "block")));

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        AssertProblem(outcome, OldKinds, "base");
    }
}
