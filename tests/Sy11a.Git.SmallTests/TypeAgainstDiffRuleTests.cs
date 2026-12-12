using Sy11a.Gate;
using Sy11a.Gate.Settings;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0104, the type of the title against the diff (0010 R-050, R-053, R-012, S-4): the finding and its fix, the paths it
/// names, the skips, and the advisory signals of R-053.
/// </summary>
public sealed class TypeAgainstDiffRuleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run over the title and the changed paths.
    private static RunContext ContextOf(
        string title,
        string[] paths,
        string branch = "feature/x",
        string state = "OPEN",
        GateSettings? settings = null)
        => TypeRuleTestSupport.Context(title, paths, branch, state, settings);

    [Fact]
    public void The_rule_is_SYG0104_and_needs_the_text_and_the_diff()
    {
        TypeAgainstDiffRule rule = new();

        Assert.Equal("SYG0104", rule.Info.Id);
        Assert.Equal(RuleInputs.PullRequestText | RuleInputs.Diff, rule.Needs);
    }

    [Fact]
    public async Task S4_a_docs_title_on_code_is_one_finding_on_the_title_line_with_a_placeholder_type_that_needs_the_operatorAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: explain the policy", ["src/Sy11a.Lint/Program.cs"]), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0104", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(1, finding.StartLine);
        Assert.NotNull(finding.Details);
        Assert.Equal("title", finding.Details.Subject);
        Assert.Equal("needs-operator", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Contains("src/Sy11a.Lint/Program.cs", finding.Message, StringComparison.Ordinal);
        Assert.Equal("gh pr edit 9 --title '<type>: explain the policy'", finding.Details.FixCommand);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.GitHubUnavailable);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task The_scope_and_the_breaking_mark_are_kept_in_the_fixAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs(x)!: y", ["src/a.cs"]), Token);

        Assert.Equal("gh pr edit 9 --title '<type>(x)!: y'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task Several_paths_that_are_no_text_are_named_by_the_first_and_a_countAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: x", ["src/a.cs", "docs/x.md", "src/b.cs", "src/c.cs"]), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("src/a.cs and 2 more", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("docs/x.md", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_paths_that_are_no_text_say_one_moreAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: x", ["src/a.cs", "src/b.cs"]), Token);

        Assert.Contains("src/a.cs and 1 more", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task S4_a_fix_title_on_text_only_is_one_finding_with_the_exact_docs_fixAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: typo", ["docs/a.md", "README.md", "LICENSE"]), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0104", finding.RuleId);
        Assert.Equal(1, finding.StartLine);
        Assert.Equal("title", finding.Details!.Subject);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.Equal("gh pr edit 9 --title 'docs: typo'", finding.Details.FixCommand);
        Assert.Contains("docs", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_text_only_fix_keeps_the_scope_and_the_breaking_markAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("feat(a,b)!: typo", ["docs/a.md"]), Token);

        Assert.Equal("gh pr edit 9 --title 'docs(a,b)!: typo'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Theory]
    [InlineData("docs: typo", "docs/a.md;README.md")]
    [InlineData("feat: x", "docs/a.md;src/a.cs")]
    [InlineData("fix: x", "src/a.cs")]
    [InlineData("feat: x", "tests/a.cs")]
    [InlineData("chore: x", ".github/workflows/x.yml")]
    public async Task A_type_that_matches_the_diff_is_cleanAsync(string title, string pathList)
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf(title, pathList.Split(';')), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_merged_pull_request_needs_the_operator_on_a_shared_refAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: x", ["src/a.cs"], state: "MERGED"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_merged_text_only_fix_needs_the_operator_tooAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: typo", ["docs/a.md"], state: "merged"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task The_backlog_dialect_has_no_type_and_is_cleanAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: x", ["src/a.cs"], settings: DialectRuleTestSupport.BacklogSettings), Token);
        RuleOutcome backlog = await new TypeAgainstDiffRule().CheckAsync(ContextOf("BL-1: x", ["src/a.cs"], settings: DialectRuleTestSupport.BacklogSettings), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        Assert.Empty(backlog.Findings);
    }

    [Theory]
    [InlineData("Add the thing")]
    [InlineData("docs:no space")]
    [InlineData("wip: x")]
    [InlineData("docs: ")]
    public async Task A_title_that_is_not_conventional_is_cleanAsync(string title)
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf(title, ["src/a.cs"]), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task An_empty_diff_is_cleanAsync()
    {
        Assert.Empty((await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: x", []), Token)).Findings);
        Assert.Empty((await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", []), Token)).Findings);
        Assert.Empty((await new TypeAgainstDiffRule().CheckAsync(ContextOf("chore: x", []), Token)).Advisory);
    }

    [Theory]
    [InlineData("release-please--branches--master")]
    [InlineData("dependabot/nuget/x")]
    public async Task A_bot_branch_is_exemptAsync(string branch)
    {
        RuleOutcome docs = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: x", ["src/a.cs"], branch), Token);
        RuleOutcome text = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", ["docs/a.md"], branch), Token);
        RuleOutcome build = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: bump", [".github/workflows/x.yml"], branch), Token);
        RuleOutcome hidden = await new TypeAgainstDiffRule().CheckAsync(ContextOf("chore: x", ["src/A/B.cs"], branch), Token);

        Assert.Empty(docs.Findings);
        Assert.Empty(text.Findings);
        Assert.Empty(build.Advisory);
        Assert.Empty(hidden.Advisory);
    }

    [Fact]
    public async Task A_release_please_title_is_exempt_on_any_branchAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("chore(master): release 0.31.0", ["src/a.cs", "docs/a.md"]), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_path_the_settings_add_as_text_is_textAsync()
    {
        GateSettings settings = TypeRuleTestSupport.TextSettings("generated/**");

        RuleOutcome docs = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: regenerate", ["generated/a.cs"], settings: settings), Token);
        RuleOutcome fix = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: regenerate", ["generated/a.cs"], settings: settings), Token);
        RuleOutcome without = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: regenerate", ["generated/a.cs"]), Token);

        Assert.Empty(docs.Findings);
        Finding finding = Assert.Single(fix.Findings);
        Assert.Equal("gh pr edit 9 --title 'docs: regenerate'", finding.Details!.FixCommand);
        _ = Assert.Single(without.Findings);
    }

    [Theory]
    [InlineData("fix: bump", "fix")]
    [InlineData("feat: bump", "feat")]
    [InlineData("fix(ci): bump", "fix")]
    public async Task A_version_type_on_build_paths_only_is_the_build_only_advisoryAsync(string title, string type)
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf(title, [".github/workflows/x.yml", "Directory.Packages.props"]), Token);

        Assert.Empty(outcome.Findings);
        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal("type-build-only", signal.Kind);
        Assert.Equal(1, signal.Line);
        Assert.Null(signal.Path);
        Assert.Equal("the diff changes only build or CI paths, typed " + type, signal.Message);
    }

    [Theory]
    [InlineData("fix(deps): bump")]
    [InlineData("fix(deps, ci): bump")]
    [InlineData("feat(deps): bump")]
    [InlineData("chore: bump")]
    [InlineData("ci: bump")]
    [InlineData("build: bump")]
    public async Task Deps_scope_and_other_types_give_no_build_only_advisoryAsync(string title)
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf(title, [".github/workflows/x.yml"]), Token);

        Assert.DoesNotContain(outcome.Advisory, static signal => signal.Kind is "type-build-only");
    }

    [Fact]
    public async Task A_version_type_on_build_and_code_gives_no_build_only_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", [".github/workflows/x.yml", "src/a.cs"]), Token);

        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_shipped_project_file_is_not_build_only_for_a_fixAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", ["src/A/A.csproj"]), Token);

        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_chore_title_on_code_is_the_hidden_code_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("chore: x", ["docs/a.md", "src/A/B.cs", "src/A/C.cs"]), Token);

        Assert.Empty(outcome.Findings);
        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal("type-hidden-code", signal.Kind);
        Assert.Equal(1, signal.Line);
        Assert.Null(signal.Path);
        Assert.Equal("the chore title hides a code change: src/A/B.cs", signal.Message);
    }

    [Fact]
    public async Task A_ci_title_on_a_shipped_project_file_is_the_hidden_code_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("ci: x", ["src/A/A.csproj"]), Token);

        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal("type-hidden-code", signal.Kind);
        Assert.Equal("the ci title hides a code change: src/A/A.csproj", signal.Message);
    }

    [Fact]
    public async Task A_build_title_on_code_is_the_hidden_code_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("build: x", ["src/A/B.cs"]), Token);

        Assert.Equal("the build title hides a code change: src/A/B.cs", Assert.Single(outcome.Advisory).Message);
    }

    [Theory]
    [InlineData("chore: x")]
    [InlineData("ci: x")]
    [InlineData("build: x")]
    public async Task A_hiding_type_on_build_tests_and_text_gives_no_advisoryAsync(string title)
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf(title, [".github/workflows/x.yml", "Directory.Packages.props", "tests/a.cs", "docs/a.md"]), Token);

        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_path_the_settings_add_as_text_is_not_hidden_codeAsync()
    {
        GateSettings settings = TypeRuleTestSupport.TextSettings("generated/**");

        RuleOutcome with = await new TypeAgainstDiffRule().CheckAsync(ContextOf("chore: x", ["generated/a.cs"], settings: settings), Token);
        RuleOutcome without = await new TypeAgainstDiffRule().CheckAsync(ContextOf("chore: x", ["generated/a.cs"]), Token);

        Assert.Empty(with.Advisory);
        _ = Assert.Single(without.Advisory);
    }

    [Fact]
    public async Task A_feat_title_on_code_gives_no_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("feat: x", ["src/a.cs"]), Token);

        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_fix_title_on_a_shipped_props_file_alone_gives_no_build_only_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", ["src/Sy11a.Analyzers/build/Sy11a.Analyzers.props"]), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_chore_title_on_a_shipped_props_file_is_the_hidden_code_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("chore: x", ["src/Sy11a.Analyzers/build/Sy11a.Analyzers.props"]), Token);

        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal("type-hidden-code", signal.Kind);
        Assert.Equal("the chore title hides a code change: src/Sy11a.Analyzers/build/Sy11a.Analyzers.props", signal.Message);
    }

    [Theory]
    [InlineData("tools/x")]
    [InlineData("scripts/x")]
    [InlineData("eng/x")]
    [InlineData("architecture.yaml")]
    [InlineData("NuGet.config")]
    public async Task A_fix_title_on_a_build_or_CI_glob_alone_is_the_build_only_advisoryAsync(string path)
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", [path]), Token);

        Assert.Equal("type-build-only", Assert.Single(outcome.Advisory).Kind);
    }

    [Fact]
    public async Task A_docs_title_on_tests_only_proposes_the_exact_test_titleAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs(x)!: y", ["tests/A/a.cs", "docs/a.md", "tests/B/b.cs"]), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 9 --title 'test(x)!: y'", finding.Details!.FixCommand);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.Contains("the type is test", finding.Message, StringComparison.Ordinal);
        Assert.Contains("tests/A/a.cs and 1 more", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("<type>", finding.Details.FixCommand, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_docs_title_on_tests_and_code_keeps_the_type_placeholderAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: y", ["tests/A/a.cs", "src/A/B.cs"]), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 9 --title '<type>: y'", finding.Details!.FixCommand);
        Assert.DoesNotContain("the type is test", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_docs_title_on_build_and_tests_keeps_the_type_placeholderAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: y", ["tests/A/a.cs", ".github/workflows/x.yml"]), Token);

        Assert.Equal("gh pr edit 9 --title '<type>: y'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task A_fix_title_on_a_path_the_settings_add_as_text_that_a_build_glob_matches_is_text_onlyAsync()
    {
        GateSettings settings = TypeRuleTestSupport.TextSettings(".github/**");

        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", [".github/README.txt"], settings: settings), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 9 --title 'docs: x'", finding.Details!.FixCommand);
        Assert.Contains("only text paths", finding.Message, StringComparison.Ordinal);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_fix_title_on_a_build_path_and_a_neutral_file_is_the_build_only_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", [".github/x.yml", ".claude/settings.json"]), Token);

        Assert.Empty(outcome.Findings);
        Assert.Equal("type-build-only", Assert.Single(outcome.Advisory).Kind);
    }

    [Theory]
    [InlineData("fix: x", ".lean-worker/profiles.json")]
    [InlineData("feat: x", ".claude/settings.json")]
    [InlineData("chore: x", ".lean-worker/profiles.json")]
    [InlineData("ci: x", ".claude/settings.json")]
    [InlineData("build: x", ".claude/settings.json")]
    public async Task A_neutral_file_alone_gives_no_finding_and_no_advisoryAsync(string title, string path)
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf(title, [path]), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_chore_title_on_a_neutral_file_and_code_is_the_hidden_code_advisory_for_the_codeAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("chore: x", [".claude/settings.json", "src/A/B.cs"]), Token);

        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal("type-hidden-code", signal.Kind);
        Assert.Equal("the chore title hides a code change: src/A/B.cs", signal.Message);
    }

    [Fact]
    public async Task A_fix_title_on_agent_configuration_text_alone_is_text_onlyAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", [".lean-worker/project.md"]), Token);

        Assert.Equal("gh pr edit 9 --title 'docs: x'", Assert.Single(outcome.Findings).Details!.FixCommand);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_docs_title_on_a_build_file_alone_says_the_type_of_the_changeAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: y", [".gitignore"]), Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("write the type of the change", message, StringComparison.Ordinal);
        Assert.DoesNotContain("code change", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_docs_title_on_code_says_the_type_of_the_code_changeAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: y", ["src/a.cs"]), Token);

        Assert.Contains("write the type of the code change", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fix_title_on_a_test_project_file_alone_gives_no_build_only_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", ["tests/X/X.csproj"]), Token);

        Assert.Empty(outcome.Findings);
        Assert.DoesNotContain(outcome.Advisory, static signal => signal.Kind is "type-build-only");
    }

    [Fact]
    public async Task A_fix_title_on_a_props_file_of_agent_configuration_is_the_build_only_advisoryAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("fix: x", [".lean-worker/x.props"]), Token);

        Assert.Empty(outcome.Findings);
        Assert.Equal("type-build-only", Assert.Single(outcome.Advisory).Kind);
    }

    [Fact]
    public async Task A_docs_title_on_neutral_agent_configuration_alone_says_the_type_of_the_changeAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: y", [".lean-worker/profiles.json"]), Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("write the type of the change", message, StringComparison.Ordinal);
        Assert.DoesNotContain("code change", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_docs_title_on_agent_configuration_and_code_says_the_type_of_the_code_changeAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: y", [".lean-worker/profiles.json", "src/a.cs"]), Token);

        Assert.Contains("write the type of the code change", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_docs_title_on_a_test_file_and_a_ci_file_says_the_type_of_the_changeAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: y", ["tests/X/a.cs", ".github/ci.yml"]), Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("write the type of the change", message, StringComparison.Ordinal);
        Assert.DoesNotContain("code change", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_docs_title_on_a_test_file_and_a_neutral_file_says_the_type_of_the_changeAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: y", ["tests/X/a.cs", ".lean-worker/profiles.json"]), Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("write the type of the change", message, StringComparison.Ordinal);
        Assert.DoesNotContain("code change", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_docs_title_on_a_gitignore_and_agent_settings_says_the_type_of_the_changeAsync()
    {
        RuleOutcome outcome = await new TypeAgainstDiffRule().CheckAsync(ContextOf("docs: y", [".gitignore", ".claude/settings.json"]), Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("write the type of the change", message, StringComparison.Ordinal);
        Assert.DoesNotContain("code change", message, StringComparison.Ordinal);
    }
}
