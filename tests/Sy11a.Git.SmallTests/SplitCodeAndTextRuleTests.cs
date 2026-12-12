using Sy11a.Gate;
using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;
using Sy11a.Git.Settings;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0111, code and text in one pull request (0010 R-064, R-012, spec C-11): the guards, the finding, the fix and the bot
/// exemption.
/// </summary>
public sealed class SplitCodeAndTextRuleTests
{
    private static readonly string[] _code = ["src/**", "tests/**", "*.props"];
    private static readonly string[] _text = ["docs/**", "AGENTS.md"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GateSettings Settings => GitSectionSettings.Split(_code, _text);

    // The run over the changed paths with the settings (default: the split's code and text paths); title null: no pull request yet.
    private static RunContext ContextOf(
        IReadOnlyList<ChangedPath> changed,
        GateSettings? settings = null,
        string? branch = "feature/x",
        string? title = "fix: x")
    {
        PullRequestText? text = title is null ? null : new PullRequestText(5, title, "body", "master", branch, "OPEN");
        GitChange change = new(branch, "origin/master", "base", "head", [], changed, text);
        return PreCreateContext.For(change, settings: settings ?? Settings);
    }

    private static ChangedPath M(string path) => new(path, 'M');

    private static ChangedPath A(string path) => new(path, 'A');

    [Fact]
    public void The_rule_is_SYG0111_and_needs_the_diff()
    {
        SplitCodeAndTextRule rule = new();

        Assert.Equal("SYG0111", rule.Info.Id);
        Assert.Equal(RuleInputs.Diff, rule.Needs);
    }

    [Fact]
    public void The_not_text_warns_against_moving_a_text_file_under_a_code_path()
        => Assert.Equal("do not move a text file under a code path to pass", new SplitCodeAndTextRule().Info.Not);

    [Fact]
    public async Task Without_the_object_the_rule_is_cleanAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M("docs/x.md")], GateSettings.Defaults(GitSettings.Section)), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task Only_code_changed_is_cleanAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M("tests/B.cs")]), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task Only_text_changed_is_cleanAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("docs/x.md"), M("AGENTS.md")]), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task No_changed_path_is_cleanAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([]), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task Code_with_text_is_one_safe_finding_on_the_first_text_pathAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M("docs/x.md")]), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0111", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("docs/x.md", finding.Path);
        Assert.Equal(1, finding.StartLine);
        Assert.NotNull(finding.Details);
        Assert.Equal("docs/x.md", finding.Details.Subject);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal(
            "the change mixes code and text: src/A.cs with docs/x.md; move the text to its own pull request",
            finding.Message);
    }

    [Fact]
    public async Task Many_paths_are_named_as_first_and_n_moreAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M("src/B.cs"), M("src/C.cs"), M("docs/x.md"), M("docs/y.md")]), Token);

        Assert.Equal(
            "the change mixes code and text: src/A.cs and 2 more with docs/x.md and 1 more; move the text to its own pull request",
            Assert.Single(outcome.Findings).Message);
    }

    [Fact]
    public async Task A_markdown_file_under_a_code_glob_is_code_unless_a_text_glob_names_itAsync()
    {
        GateSettings settings = GitSectionSettings.Split(["src/**"], ["docs/**"]);

        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M("src/X/AnalyzerReleases.Unshipped.md")], settings), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_configured_text_glob_beats_a_code_globAsync()
    {
        GateSettings settings = GitSectionSettings.Split(["src/**"], ["src/notes.txt"]);

        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M("src/notes.txt")], settings), Token);

        Assert.Equal("src/notes.txt", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task A_path_no_set_names_is_other_and_gives_no_mixAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M(".claude/x.json")]), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_deleted_text_path_countsAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), new ChangedPath("docs/old.md", 'D')]), Token);

        Assert.Equal("docs/old.md", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task The_fix_removes_added_text_and_restores_the_others_from_the_baseAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), A("docs/new.md"), M("docs/old one.md"), new ChangedPath("AGENTS.md", 'D')]), Token);

        Assert.Equal(
            "git rm -- 'docs/new.md' && git checkout base -- 'docs/old one.md' 'AGENTS.md' && git commit -m 'chore: move the text changes to their own pull request'",
            Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task The_fix_of_added_text_only_has_no_checkoutAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), A("docs/new.md")]), Token);

        string fix = Assert.Single(outcome.Findings).Details!.FixCommand!;
        Assert.StartsWith("git rm -- 'docs/new.md' && git commit", fix, StringComparison.Ordinal);
        Assert.DoesNotContain("checkout", fix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_fix_of_modified_text_only_has_no_rmAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M("docs/x.md")]), Token);

        string fix = Assert.Single(outcome.Findings).Details!.FixCommand!;
        Assert.StartsWith("git checkout base -- 'docs/x.md' && git commit", fix, StringComparison.Ordinal);
        Assert.DoesNotContain("git rm", fix, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("release-please--branches--master", "chore: x")]
    [InlineData("dependabot/nuget/x", "chore: x")]
    [InlineData("feature/x", "chore(master): release 1.2.3")]
    public async Task A_bot_pull_request_is_exemptAsync(string branch, string title)
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M("docs/x.md")], branch: branch, title: title), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_normal_branch_without_pull_request_text_still_runsAsync()
    {
        RuleOutcome outcome = await new SplitCodeAndTextRule().CheckAsync(ContextOf([M("src/A.cs"), M("docs/x.md")], title: null), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Theory]
    [InlineData("src/A.cs", "Code")]
    [InlineData("tests/A/B.cs", "Code")]
    [InlineData("Directory.Build.props", "Code")]
    [InlineData("docs/x.md", "Text")]
    [InlineData("AGENTS.md", "Text")]
    [InlineData("src/X/README.md", "Code")]
    [InlineData("README.md", "Text")]
    [InlineData("LICENSE", "Text")]
    [InlineData(".claude/x.json", "Other")]
    public void ClassOf_follows_text_then_code_then_built_in_text(string path, string expected)
        => Assert.Equal(expected, SplitCodeAndText.ClassOf(path, _code, _text).ToString());

    [Fact]
    public void ClassOf_lets_a_configured_text_glob_beat_a_code_glob()
        => Assert.Equal(SplitClass.Text, SplitCodeAndText.ClassOf("src/n.txt", ["src/**"], ["src/n.txt"]));

    [Fact]
    public void ClassOf_with_no_globs_uses_the_built_in_text_only()
    {
        Assert.Equal(SplitClass.Text, SplitCodeAndText.ClassOf("docs/a.md", [], []));
        Assert.Equal(SplitClass.Other, SplitCodeAndText.ClassOf("src/a.cs", [], []));
    }
}
