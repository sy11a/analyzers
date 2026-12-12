using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.Tests;

/// <summary>
/// SYG0106 reads the files the base settings named and follows a renamed file through them (0010 R-052, issue 764): a dropped
/// list entry, a renamed catalog or globalconfig, two rename candidates, the same-name move, base settings that do not load.
/// The settings of the base are read through the gate's own object reads (issue #975), so the base is a real repository here: a
/// small test may not start a process (case 0002 R-025).
/// </summary>
public sealed class GateSignalsBaseSettingsTests : IDisposable
{
    private const string SettingsFile = "sy11a-analyzers.json";

    private const string Other = "policy/other.globalconfig";

    private const string RenamedConfig = "policy/renamed.globalconfig";

    private const string RenamedCatalog = "catalog/rules-v2.json";

    private readonly List<BaseSettingsRepository> _repositories = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A repository whose base commit holds the settings file of the base and the catalog they name: a settings file that names
    // a file the base does not hold does not load, and the base then names no file at all.
    private async Task<BaseSettingsRepository> BaseRepositoryAsync(string? baseSettings, params string[] alsoHeld)
    {
        BaseSettingsRepository repository = await BaseSettingsRepository.CreateAsync(baseSettings, [Catalog, .. alsoHeld]);
        _repositories.Add(repository);
        return repository;
    }

    public void Dispose()
    {
        foreach (BaseSettingsRepository repository in _repositories)
        {
            repository.Dispose();
        }
    }

    private async Task<RunContext> BuildAsync(string name, string title)
    {
        return name switch
        {
            nameof(ListedFileLiftedAsync) => await ListedFileLiftedAsync(await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig)), title),
            nameof(ListedFileDeletedAsync) => await ListedFileDeletedAsync(await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig)), title),
            nameof(WholeListRemovedAsync) => await WholeListRemovedAsync(await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig)), title),
            nameof(CatalogRenamedWithNewIdAsync) => await CatalogRenamedWithNewIdAsync(await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig)), title),
            nameof(ConfigRenamedDroppingKeyAsync) => await ConfigRenamedDroppingKeyAsync(await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig)), title),
            nameof(TwoCandidatesAsync) => await TwoCandidatesAsync(await BaseRepositoryAsync(SettingsJson(Catalog, "policy/a1.globalconfig", "policy/a2.globalconfig")), title),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    // The base lists A; the head lists another file only, and A loses its none key.
    private static Task<RunContext> ListedFileLiftedAsync(BaseSettingsRepository repository, string title)
    {
        Dictionary<string, string> files = Files(
            GlobalConfig,
            GlobalConfigOf(("CA1", "none"), ("CA2", "error")),
            GlobalConfigOf(("CA2", "error")),
            repository.BaseSha);
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, GlobalConfig));
        return Task.FromResult(Context(
            title,
            [GlobalConfig, SettingsFile],
            files,
            SignalSettings(globalConfigs: [Other]),
            headFiles: [Catalog, Other, GlobalConfig],
            baseFiles: [Catalog, GlobalConfig, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root));
    }

    // The base lists A; the head lists another file only, and A is deleted.
    private static Task<RunContext> ListedFileDeletedAsync(BaseSettingsRepository repository, string title)
    {
        Dictionary<string, string> files = Files(
            GlobalConfig,
            GlobalConfigOf(("CA1", "none"), ("CA2", "error")),
            headText: null,
            repository.BaseSha);
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, GlobalConfig));
        return Task.FromResult(Context(
            title,
            [GlobalConfig, SettingsFile],
            files,
            SignalSettings(globalConfigs: [Other]),
            deleted: [GlobalConfig],
            headFiles: [Catalog, Other],
            baseFiles: [Catalog, GlobalConfig, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root));
    }

    // The base lists A; the head has no gateSignals at all, and A loses its none key.
    private static Task<RunContext> WholeListRemovedAsync(BaseSettingsRepository repository, string title)
    {
        Dictionary<string, string> files = Files(
            GlobalConfig,
            GlobalConfigOf(("CA1", "none")),
            GlobalConfigOf(("CA9", "error")),
            repository.BaseSha);
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, GlobalConfig));
        return Task.FromResult(Context(
            title,
            [GlobalConfig, SettingsFile],
            files,
            NoSignalSettings(),
            headFiles: [GlobalConfig],
            baseFiles: [Catalog, GlobalConfig, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root));
    }

    // The catalog is renamed; the head file holds the same ids plus one.
    private static Task<RunContext> CatalogRenamedWithNewIdAsync(BaseSettingsRepository repository, string title)
        => Task.FromResult(CatalogRename(repository, title, CatalogOf("CA1", "CA2", "SYX1")));

    private static RunContext CatalogRename(
        BaseSettingsRepository repository,
        string title,
        string headCatalog,
        string? baseCatalog = null)
    {
        Dictionary<string, string> files = Files(Catalog, baseCatalog ?? CatalogOf("CA1", "CA2"), headText: null, repository.BaseSha);
        _ = With(files, HeadSha, RenamedCatalog, headCatalog);
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, GlobalConfig));
        return Context(
            title,
            [Catalog, RenamedCatalog, SettingsFile],
            files,
            SignalSettings(catalog: RenamedCatalog),
            deleted: [Catalog],
            headFiles: [RenamedCatalog, GlobalConfig],
            baseFiles: [Catalog, GlobalConfig, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);
    }

    private static RunContext ConfigRename(
        BaseSettingsRepository repository,
        string title,
        string baseText,
        string headText)
    {
        Dictionary<string, string> files = Files(GlobalConfig, baseText, headText: null, repository.BaseSha);
        _ = With(files, HeadSha, RenamedConfig, headText);
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, GlobalConfig));
        return Context(
            title,
            [GlobalConfig, RenamedConfig, SettingsFile],
            files,
            SignalSettings(globalConfigs: [RenamedConfig]),
            deleted: [GlobalConfig],
            headFiles: [Catalog, RenamedConfig],
            baseFiles: [Catalog, GlobalConfig, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);
    }

    private static Task<RunContext> ConfigRenamedDroppingKeyAsync(BaseSettingsRepository repository, string title)
    {
        string baseText = GlobalConfigOf(("CA1", "none"), ("CA2", "none"), ("CA3", "error"));
        string headText = GlobalConfigOf(("CA2", "none"), ("CA3", "error"));
        return Task.FromResult(ConfigRename(repository, title, baseText, headText));
    }

    // Two base-only files are deleted, and one new file is added: no base for it.
    private static Task<RunContext> TwoCandidatesAsync(BaseSettingsRepository repository, string title)
    {
        const string first = "policy/a1.globalconfig";
        const string second = "policy/a2.globalconfig";
        Dictionary<string, string> files = Files(first, GlobalConfigOf(("CA1", "none")), headText: null, repository.BaseSha);
        _ = With(files, repository.BaseSha, second, GlobalConfigOf(("CA2", "none")));
        _ = With(files, HeadSha, RenamedConfig, GlobalConfigOf(("CA1", "none"), ("CA2", "none")));
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, first, second));
        return Task.FromResult(Context(
            title,
            [first, second, RenamedConfig, SettingsFile],
            files,
            SignalSettings(globalConfigs: [RenamedConfig]),
            deleted: [first, second],
            headFiles: [Catalog, RenamedConfig],
            baseFiles: [Catalog, first, second, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root));
    }

    [Fact]
    public async Task A_file_dropped_from_the_list_and_lifted_in_the_same_change_is_a_finding_that_names_the_dropAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        RunContext context = await ListedFileLiftedAsync(repository, "fix: x");

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA2", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_dropped_from_the_list_and_deleted_in_the_same_change_is_a_findingAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        RunContext context = await ListedFileDeletedAsync(repository, "fix: x");

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_head_with_no_gateSignals_still_checks_the_files_the_base_namedAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        RunContext context = await WholeListRemovedAsync(repository, "fix: x");

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Contains("drops the none setting of CA1", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_dropped_from_the_list_and_left_unchanged_is_cleanAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        Dictionary<string, string> files = Files(
            GlobalConfig,
            GlobalConfigOf(("CA1", "none")),
            GlobalConfigOf(("CA1", "none")),
            repository.BaseSha);
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, GlobalConfig));
        RunContext context = Context(
            "fix: x",
            ["README.md", SettingsFile],
            files,
            SignalSettings(globalConfigs: [Other]),
            headFiles: [Catalog, Other, GlobalConfig],
            baseFiles: [Catalog, GlobalConfig, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);

        Assert.Empty((await new GateSignalsRule().CheckAsync(context, Token)).Findings);
    }

    [Fact]
    public async Task A_renamed_catalog_adds_only_the_new_idAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        RunContext context = await CatalogRenamedWithNewIdAsync(repository, "fix: x");

        string message = Assert.Single((await new GateSignalsRule().CheckAsync(context, Token)).Findings).Message;

        Assert.Contains("adds SYX1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("adds CA1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("adds CA2", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pure_catalog_rename_is_cleanAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        RunContext context = CatalogRename(repository, "fix: x", CatalogOf("CA1", "CA2"));

        Assert.Empty((await new GateSignalsRule().CheckAsync(context, Token)).Findings);
    }

    [Fact]
    public async Task A_pure_globalconfig_rename_is_cleanAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        string text = GlobalConfigOf(("CA1", "none"), ("CA2", "error"));
        RunContext context = ConfigRename(repository, "fix: x", text, text);

        Assert.Empty((await new GateSignalsRule().CheckAsync(context, Token)).Findings);
    }

    [Fact]
    public async Task A_globalconfig_rename_that_drops_a_none_key_names_that_drop_onlyAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        RunContext context = await ConfigRenamedDroppingKeyAsync(repository, "fix: x");

        string message = Assert.Single((await new GateSignalsRule().CheckAsync(context, Token)).Findings).Message;

        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA2", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA3", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_deleted_candidates_for_one_renamed_file_are_not_paired_and_both_count_as_droppedAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, "policy/a1.globalconfig", "policy/a2.globalconfig"));
        RunContext context = await TwoCandidatesAsync(repository, "fix: x");

        string message = Assert.Single((await new GateSignalsRule().CheckAsync(context, Token)).Findings).Message;

        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.Contains("drops the none setting of CA2", message, StringComparison.Ordinal);
    }

    // Two base-only files are deleted (the lists name both), and one file is added at the head. Each base file is given with its text.
    private static Task<RunContext> MovedAsync(
        BaseSettingsRepository repository,
        string headPath,
        (string Path, string Text)[] deletedBase,
        string headText)
    {
        Dictionary<string, string> files = [with(global::System.StringComparer.Ordinal)];
        foreach ((string path, string text) in deletedBase)
        {
            _ = With(files, repository.BaseSha, path, text);
        }

        _ = With(files, HeadSha, headPath, headText);
        string[] oldPaths = [.. deletedBase.Select(static entry => entry.Path)];
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, oldPaths));
        return Task.FromResult(Context(
            "fix: x",
            [.. oldPaths, headPath, SettingsFile],
            files,
            SignalSettings(globalConfigs: [headPath]),
            deleted: oldPaths,
            headFiles: [Catalog, headPath],
            baseFiles: [Catalog, .. oldPaths, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root));
    }

    [Fact]
    public async Task Of_two_deleted_candidates_the_one_with_the_file_name_of_the_head_path_is_the_baseAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, "old/x.globalconfig", "old/y.globalconfig"));
        string xText = GlobalConfigOf(("CA1", "none"), ("CA2", "error"));
        RunContext context = await MovedAsync(
            repository,
            "new/x.globalconfig",
            [("old/x.globalconfig", xText), ("old/y.globalconfig", GlobalConfigOf(("CA3", "error")))],
            xText);

        // A pure rename of x, and y holds no exemption: nothing is dropped.
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task The_file_name_pairing_does_not_depend_on_the_order_of_the_candidatesAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, "old/x.globalconfig", "old/y.globalconfig"));
        string xText = GlobalConfigOf(("CA1", "none"), ("CA2", "error"));
        RunContext context = await MovedAsync(
            repository,
            "new/x.globalconfig",
            [("old/y.globalconfig", GlobalConfigOf(("CA3", "error"))), ("old/x.globalconfig", xText)],
            xText);

        Assert.Empty((await new GateSignalsRule().CheckAsync(context, Token)).Findings);
    }

    [Fact]
    public async Task The_paired_candidate_is_compared_with_the_head_and_the_other_candidate_is_checked_on_its_ownAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, "old/x.globalconfig", "old/y.globalconfig"));
        RunContext context = await MovedAsync(
            repository,
            "new/x.globalconfig",
            [
                ("old/x.globalconfig", GlobalConfigOf(("CA1", "none"), ("CA2", "error"))),
                ("old/y.globalconfig", GlobalConfigOf(("CA4", "none"))),
            ],
            GlobalConfigOf(("CA2", "error")));

        string message = Assert.Single((await new GateSignalsRule().CheckAsync(context, Token)).Findings).Message;

        // x loses CA1 against its own head, y loses CA4 against nothing.
        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.Contains("drops the none setting of CA4", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA2", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_deleted_candidates_none_with_the_file_name_of_the_head_path_leave_the_base_unknownAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, "old/x.globalconfig", "old/y.globalconfig"));
        RunContext context = await MovedAsync(
            repository,
            "new/z.globalconfig",
            [("old/x.globalconfig", GlobalConfigOf(("CA1", "none"))), ("old/y.globalconfig", GlobalConfigOf(("CA2", "none")))],
            GlobalConfigOf(("CA1", "none"), ("CA2", "none")));

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.Contains("drops the none setting of CA2", message, StringComparison.Ordinal);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task Two_deleted_candidates_that_both_have_the_file_name_of_the_head_path_leave_the_base_unknownAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, "old/a/x.globalconfig", "old/b/x.globalconfig"));
        RunContext context = await MovedAsync(
            repository,
            "new/x.globalconfig",
            [("old/a/x.globalconfig", GlobalConfigOf(("CA1", "none"))), ("old/b/x.globalconfig", GlobalConfigOf(("CA2", "none")))],
            GlobalConfigOf(("CA1", "none"), ("CA2", "none")));

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.Contains("drops the none setting of CA2", message, StringComparison.Ordinal);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task The_file_name_is_compared_ordinally_so_a_name_that_differs_in_case_is_not_the_sameAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, "old/X.globalconfig", "old/y.globalconfig"));
        RunContext context = await MovedAsync(
            repository,
            "new/x.globalconfig",
            [("old/X.globalconfig", GlobalConfigOf(("CA1", "none"))), ("old/y.globalconfig", GlobalConfigOf(("CA2", "none")))],
            GlobalConfigOf(("CA1", "none"), ("CA2", "none")));

        string message = Assert.Single((await new GateSignalsRule().CheckAsync(context, Token)).Findings).Message;

        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.Contains("drops the none setting of CA2", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changed_settings_are_read_at_the_baseAsync()
    {
        // The base's settings file is read through the gate's own object reads: the base names GlobalConfig, the head names
        // another file, and the file the base named loses its none key. The reader of the run is not asked for it.
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        RunContext context = await ListedFileLiftedAsync(repository, "fix: x");

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Contains("drops the none setting of CA1", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
        FakeGitReader git = Assert.IsType<FakeGitReader>(context.Git);
        Assert.DoesNotContain("read:" + repository.BaseSha + ":" + SettingsFile, git.Reads, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_renamed_head_path_pairs_with_the_deleted_base_only_path_before_a_same_name_deleted_pathAsync()
    {
        const string oldConfig = "cfg/old.globalconfig";
        const string newConfig = "cfg/new.globalconfig";
        const string unrelated = "other/new.globalconfig";
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, oldConfig));
        Dictionary<string, string> files = Files(oldConfig, GlobalConfigOf(("CA1", "none"), ("CA2", "error")), headText: null, repository.BaseSha);
        _ = With(files, repository.BaseSha, unrelated, GlobalConfigOf(("CA9", "none")));
        _ = With(files, HeadSha, newConfig, GlobalConfigOf(("CA2", "error")));
        _ = With(files, repository.BaseSha, SettingsFile, SettingsJson(Catalog, oldConfig));
        RunContext context = Context(
            "fix: x",
            [oldConfig, newConfig, unrelated, SettingsFile],
            files,
            SignalSettings(globalConfigs: [newConfig]),
            deleted: [oldConfig, unrelated],
            headFiles: [Catalog, newConfig],
            baseFiles: [Catalog, oldConfig, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("drops the none setting of CA1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA9", message, StringComparison.Ordinal);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_broken_base_catalog_under_a_rename_is_a_SYG_CATALOG_problem_that_names_the_base_pathAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync(SettingsJson(Catalog, GlobalConfig));
        RunContext context = CatalogRename(repository, "fix: x", CatalogOf("CA1"), baseCatalog: "{ not json");

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        ToolProblem problem = Assert.IsType<ToolProblem>(outcome.Problem);
        Assert.Equal("SYG-CATALOG", problem.Id);
        Assert.Contains(Catalog, problem.Message, StringComparison.Ordinal);
        Assert.Contains("base", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Base_settings_that_are_not_JSON_leave_the_head_list_aloneAsync()
    {
        BaseSettingsRepository repository = await BaseRepositoryAsync("{ not json");
        Dictionary<string, string> files = Files(
            GlobalConfig,
            GlobalConfigOf(("CA1", "none")),
            GlobalConfigOf(("CA2", "error")),
            repository.BaseSha);
        RunContext context = Context(
            "fix: x",
            [GlobalConfig, SettingsFile],
            files,
            baseFiles: [Catalog, GlobalConfig, SettingsFile],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Contains("drops the none setting of CA1", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task Base_settings_that_are_missing_leave_the_head_list_aloneAsync()
    {
        // A base that holds no settings file names no file: the defaults are the base's list.
        BaseSettingsRepository repository = await BaseRepositoryAsync(baseSettings: null);
        Dictionary<string, string> files = Files(
            GlobalConfig,
            GlobalConfigOf(("CA1", "none")),
            GlobalConfigOf(("CA2", "error")),
            repository.BaseSha);
        RunContext context = Context(
            "fix: x",
            [GlobalConfig, SettingsFile],
            files,
            baseFiles: [Catalog, GlobalConfig],
            baseSha: repository.BaseSha,
            repositoryRoot: repository.Root);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Contains("drops the none setting of CA1", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
        Assert.Null(outcome.Problem);
    }

    [Theory]
    [InlineData(nameof(ListedFileLiftedAsync))]
    [InlineData(nameof(ListedFileDeletedAsync))]
    [InlineData(nameof(WholeListRemovedAsync))]
    [InlineData(nameof(CatalogRenamedWithNewIdAsync))]
    [InlineData(nameof(ConfigRenamedDroppingKeyAsync))]
    [InlineData(nameof(TwoCandidatesAsync))]
    public async Task A_feat_title_is_clean_in_every_scenarioAsync(string scenario)
    {
        RunContext context = await BuildAsync(scenario, "feat: x");

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Theory]
    [InlineData(nameof(ListedFileLiftedAsync))]
    [InlineData(nameof(ListedFileDeletedAsync))]
    [InlineData(nameof(WholeListRemovedAsync))]
    [InlineData(nameof(CatalogRenamedWithNewIdAsync))]
    [InlineData(nameof(ConfigRenamedDroppingKeyAsync))]
    [InlineData(nameof(TwoCandidatesAsync))]
    public async Task A_fix_title_is_a_finding_in_every_scenarioAsync(string scenario)
    {
        RunContext context = await BuildAsync(scenario, "fix: x");

        _ = Assert.Single((await new GateSignalsRule().CheckAsync(context, Token)).Findings);
    }
}
