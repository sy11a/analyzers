using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0106 with a git that cannot answer (0010 R-011): a <see cref="GitReadException"/> from the reader is the SYG-GIT problem that
/// ends the run, not a crash; a failure of any other type is not the rule's to swallow.
/// </summary>
public sealed class GateSignalsGitFailureTests
{
    private const string Failure = "git ls-tree -r failed (exit 128): fatal: bad object head";

    private static readonly string[] _catalogPath = [Catalog];

    private static readonly string[] _defaultHeadFiles = [Catalog, GlobalConfig];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RunContext WithGit(string title, FakeGitReader git, GateSettings? settings = null, string[]? paths = null)
    {
        RunContext context = Context(title, paths ?? _catalogPath, Files(Catalog, CatalogOf("CA1"), CatalogOf("CA1", "CA2")), settings);
        return context with { Git = git };
    }

    private static FakeGitReader Reader(string? readFails = null, string? listFails = null, Exception? readThrows = null, string[]? headFiles = null)
    {
        return new FakeGitReader
        {
            Files = Files(Catalog, CatalogOf("CA1"), CatalogOf("CA1", "CA2")),
            HeadFiles = headFiles ?? _defaultHeadFiles,
            ReadFailsWith = readFails,
            ListFailsWith = listFails,
            ReadThrows = readThrows,
        };
    }

    private static void AssertGitProblem(RuleOutcome outcome, string innerMessage)
    {
        Assert.Empty(outcome.Findings);
        ToolProblem problem = Assert.IsType<ToolProblem>(outcome.Problem);
        Assert.Equal("SYG-GIT", problem.Id);
        Assert.Contains(innerMessage, problem.Message, StringComparison.Ordinal);
        Assert.Contains("SYG0106", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_list_of_the_head_files_that_fails_is_the_SYG_GIT_problem_and_not_a_crashAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(WithGit("fix: x", Reader(listFails: Failure)), Token);

        AssertGitProblem(outcome, Failure);
    }

    [Fact]
    public async Task A_read_of_a_signal_file_that_fails_is_the_SYG_GIT_problem_and_not_a_crashAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(WithGit("fix: x", Reader(readFails: "git cat-file blob head:catalog/rules.json failed (exit 128): fatal: bad object")), Token);

        AssertGitProblem(outcome, "fatal: bad object");
    }

    [Fact]
    public async Task A_rule_kinds_read_that_fails_is_the_SYG_GIT_problemAsync()
    {
        FakeGitReader git = Reader(readFails: Failure, headFiles: [Catalog, GlobalConfig, RuleKindsPath]);
        RunContext context = WithGit("fix: x", git, SignalSettings(ruleKinds: RuleKindsPath), [RuleKindsPath]);

        AssertGitProblem(await new GateSignalsRule().CheckAsync(context, Token), Failure);
    }

    [Fact]
    public async Task A_message_with_a_line_break_reaches_the_problem_as_the_reader_gave_itAsync()
    {
        const string multiline = "git cat-file blob failed (exit 128): fatal: bad object\nerror: the object is corrupt";

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(WithGit("fix: x", Reader(listFails: multiline)), Token);

        AssertGitProblem(outcome, "fatal: bad object");
        Assert.Contains("the object is corrupt", outcome.Problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_git_under_a_feat_title_is_never_asked_and_is_cleanAsync()
    {
        FakeGitReader git = Reader(readFails: Failure, listFails: Failure);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(WithGit("feat: x", git), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
        Assert.Empty(git.Reads);
    }

    [Fact]
    public async Task A_failing_git_with_no_gateSignals_is_never_asked_and_is_cleanAsync()
    {
        FakeGitReader git = Reader(readFails: Failure, listFails: Failure);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(WithGit("fix: x", git, NoSignalSettings()), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
        Assert.Empty(git.Reads);
    }

    [Fact]
    public async Task A_failure_of_another_type_is_not_swallowed_by_the_ruleAsync()
    {
        FakeGitReader git = Reader(readThrows: new AffectedException("raw failure of the shared library"));

        AffectedException error = await Assert.ThrowsAsync<AffectedException>(async () => await new GateSignalsRule().CheckAsync(WithGit("fix: x", git), Token));

        Assert.Contains("raw failure", error.Message, StringComparison.Ordinal);
    }
}
