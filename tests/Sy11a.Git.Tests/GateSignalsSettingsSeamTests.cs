using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.Tests;

/// <summary>
/// The settings of the base commit as SYG0106 reads them (0010 R-052, issue 764): through the gate's own object reads, over
/// the tree of the base commit (issue #975). A git that cannot answer is the SYG-GIT problem that ends the run, as it was when
/// the view of the base read it itself.
/// </summary>
public sealed class GateSignalsSettingsSeamTests : IDisposable
{
    private const string SettingsFile = "sy11a-analyzers.json";

    private const string Other = "policy/other.globalconfig";

    // The object id of a commit the repository does not have.
    private const string AbsentBase = "0123456789abcdef0123456789abcdef01234567";

    private readonly List<BaseSettingsRepository> _repositories = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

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

    [Fact]
    public async Task The_settings_of_the_base_are_read_from_the_commit_the_base_namesAsync()
    {
        // The repository holds another settings file at its head; the rule reads the base, and the base named GlobalConfig.
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        // A commit on top of the base that holds another settings file: the head of the repository is not the base.
        _ = await repository.Fixture.CommitFileAsync(SettingsFile, SettingsJson(Catalog, Other), "chore: the settings of the head", Token);

        Dictionary<string, string> files = Files(
            GlobalConfig,
            GlobalConfigOf(("CA1", "none"), ("CA2", "error")),
            GlobalConfigOf(("CA2", "error")),
            repository.BaseSha);
        RunContext context = Context(
            "fix: x",
            [GlobalConfig, SettingsFile],
            files,
            SignalSettings(globalConfigs: [Other]),
            headFiles: [Catalog, Other, GlobalConfig],
            baseFiles: [Catalog, GlobalConfig, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Contains("drops the none setting of CA1", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_base_settings_read_that_git_cannot_answer_is_the_SYG_GIT_problemAsync()
    {
        // The base is a commit the repository does not have: its tree cannot be listed, and the failure is the SYG-GIT problem
        // that ends the run, on git's own words and with the command that failed.
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));

        Dictionary<string, string> files = Files(
            GlobalConfig,
            GlobalConfigOf(("CA1", "none"), ("CA2", "error")),
            GlobalConfigOf(("CA2", "error")),
            AbsentBase);
        RunContext context = Context(
            "fix: x",
            [GlobalConfig, SettingsFile],
            files,
            SignalSettings(globalConfigs: [Other]),
            headFiles: [Catalog, Other, GlobalConfig],
            baseFiles: [Catalog, GlobalConfig, SettingsFile],
            baseSha: AbsentBase,
            repositoryRoot: repository.Root);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Empty(outcome.Findings);
        ToolProblem problem = Assert.IsType<ToolProblem>(outcome.Problem);
        Assert.Equal("SYG-GIT", problem.Id);
        Assert.Contains("SYG0106 could not read the repository", problem.Message, StringComparison.Ordinal);
        Assert.Contains("git ls-tree -r -l -z --full-tree " + AbsentBase, problem.Message, StringComparison.Ordinal);
        Assert.Contains("failed (exit", problem.Message, StringComparison.Ordinal);
    }
}
