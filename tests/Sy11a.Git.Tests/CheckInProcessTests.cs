using System.Reflection;

namespace Sy11a.Git.Tests;

/// <summary>
/// <c>sy11a-git check</c> run in this process (0010 R-001, R-002, R-003, R-010, R-011), so that coverage sees the command line,
/// the check command and the report writer: exit codes, the SARIF and Markdown reports, the usage errors and what a missing
/// GitHub means at each run point. GitHub is a stub <c>gh</c> first on <c>PATH</c> for the run: no test reaches the network or
/// the real gh. The process tests in <see cref="CheckCliTests"/> stay as the end-to-end proof.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class CheckInProcessTests
{
    private static readonly string[] _helpOptions = ["--base", "--head", "--branch", "--title", "--body-file", "--pr", "--point", "--output"];

    private static readonly string[] _unknownSubcommand = ["bogus"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task AssertUsageErrorAsync(GitFixture fixture, string expectedMessagePart, params string[] arguments)
    {
        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, ["check", .. arguments]);

        CliAsserts.UsageError(run, fixture);
        Assert.Contains(expectedMessagePart, SarifFile.Read(fixture.DefaultSarif).Text, StringComparison.Ordinal);
        Assert.Contains("SYG-USAGE", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_command_the_root_shows_its_helpAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Contains("sy11a-git: branch, commit and pull-request gate", run.Output, StringComparison.Ordinal);
        Assert.Contains("check", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_option_of_check_exits_2_and_names_the_option_in_processAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check", "--bogus-opt");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("--bogus-opt", run.Error, StringComparison.Ordinal);
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Contains("SYG-USAGE", sarif.ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task An_option_without_its_value_exits_2_with_a_usage_report_in_processAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check", "--base");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-USAGE", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_usage_error_writes_its_report_where_output_saysAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string output = Path.Combine(fixture.SideDirectory, "usage.sarif");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check", "--bogus-opt", "--output", output);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-USAGE", SarifFile.Read(output).ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_broken_settings_file_is_reported_before_an_unreachable_github_at_local_ciAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync("sy11a-analyzers.json", "{ \"schemaVersion\": 1, \"git\": { \"typo\": true } }\n", "chore: settings", Token);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--pr", "7", "--point", "local-ci");

        Assert.True(run.ExitCode is 2, run.Describe());
        IReadOnlyList<string> problems = SarifFile.Read(fixture.DefaultSarif).ProblemIds;
        Assert.Contains("SY-SETTINGS", problems, StringComparer.Ordinal);
        Assert.DoesNotContain("SYG-GH", problems, StringComparer.Ordinal);
        Assert.Empty(gh.Calls);
    }

    [Fact]
    public async Task A_head_tree_git_cannot_read_is_SY_SETTINGS_could_not_be_read_and_exit_2Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string tree = (await fixture.GitAsync(Token, "rev-parse", "HEAD^{tree}")).Trim();
        string loose = Path.Combine(fixture.WorkDirectory, ".git", "objects", tree[..2], tree[2..]);
        Assert.True(File.Exists(loose), "the tree object of the fixture is loose: " + loose);
        File.Delete(loose);

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check");

        Assert.True(run.ExitCode is 2, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Contains("SY-SETTINGS", sarif.ProblemIds, StringComparer.Ordinal);
        Assert.Contains("could not be read", sarif.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pre-push")]
    [InlineData("pre-create")]
    public async Task With_pr_named_and_github_offline_the_skip_reason_is_that_of_github_and_not_a_missing_pr_optionAsync(string point)
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--pr", "7", "--point", point, "--base", "origin/master");

        Assert.True(run.ExitCode is 0, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.NotEmpty(sarif.NotCheckedRuleIds);
        Assert.DoesNotContain("no pull request text", sarif.Text, StringComparison.Ordinal);
        Assert.Contains("no such host", sarif.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_subcommand_exits_2_in_processAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "bogus");

        Assert.True(run.ExitCode is 2, run.Describe());
    }

    [Fact]
    public async Task The_entry_point_exits_2_for_an_unknown_subcommand_in_processAsync()
    {
        MethodInfo main = typeof(Program).GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!;
        TextWriter previousOut = Console.Out;
        TextWriter previousError = Console.Error;
        await using StringWriter output = new();
        await using StringWriter error = new();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            Task<int> run = (Task<int>)main.Invoke(null, [_unknownSubcommand])!;

            Assert.Equal(2, await run);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    [Fact]
    public async Task The_check_help_lists_its_optionsAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check", "--help");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.All(_helpOptions, option => Assert.Contains(option, run.Output, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_clean_check_exits_0_writes_sarif_at_the_default_path_and_prints_the_markdown_reportAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.True(File.Exists(fixture.DefaultSarif), run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Equal("sy11a-git", sarif.ToolName);
        Assert.Equal(0, sarif.ResultCount);
        Assert.Empty(sarif.ProblemIds);
        Assert.Contains("sy11a-git", run.Output, StringComparison.Ordinal);
        Assert.Contains("sarif: " + fixture.DefaultSarif, run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_output_option_moves_the_sarif_file_and_a_relative_path_is_taken_from_the_repositoryAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string absolute = Path.Combine(fixture.SideDirectory, "out", "r.sarif");

        GitRun absoluteRun = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check", "--output", absolute);
        GitRun relativeRun = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check", "-o", Path.Combine("reports", "r.sarif"));

        Assert.True(absoluteRun.ExitCode is 0, absoluteRun.Describe());
        Assert.True(File.Exists(absolute), absoluteRun.Describe());
        Assert.Contains("sarif: " + absolute, absoluteRun.Output, StringComparison.Ordinal);
        Assert.True(relativeRun.ExitCode is 0, relativeRun.Describe());
        Assert.True(File.Exists(Path.Combine(fixture.WorkDirectory, "reports", "r.sarif")), relativeRun.Describe());
        Assert.False(File.Exists(fixture.DefaultSarif));
    }

    [Fact]
    public async Task The_report_carries_the_base_and_the_changed_pathsAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string baseSha = (await fixture.GitAsync(Token, "rev-parse", "origin/master")).Trim();

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Equal("origin/master", sarif.BaseRef);
        Assert.Equal(baseSha, sarif.BaseSha);
        Assert.Empty(sarif.ProjectAndFrameworkValues);
    }

    [Theory]
    [InlineData("pre-push")]
    [InlineData("pre-create")]
    [InlineData("local-ci")]
    [InlineData("merge")]
    public async Task Every_run_point_checks_a_planned_pull_request_text_from_title_and_body_file_cleanAsync(string point)
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "What and how verified.\n", Token);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--title", "feat: add a", "--body-file", body, "--point", point, "--branch", "feature/x", "--head", "HEAD", "--base", "origin/master");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(SarifFile.Read(fixture.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task S4_a_docs_title_on_a_code_diff_is_SYG0104_at_pre_create_and_exits_1Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = await BodyFileAsync(fixture);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--title", "docs: explain", "--body-file", body, "--point", "pre-create", "--branch", "feature/x", "--head", "HEAD", "--base", "origin/master");

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Contains("SYG0104", sarif.RuleIds, StringComparer.Ordinal);
        Assert.Empty(sarif.ProblemIds);
        Assert.Contains("src/a.txt", sarif.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task S4_the_same_diff_with_a_feat_title_exits_0_at_pre_createAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = await BodyFileAsync(fixture);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--title", "feat: explain", "--body-file", body, "--point", "pre-create", "--branch", "feature/x", "--head", "HEAD", "--base", "origin/master");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.DoesNotContain("SYG0104", SarifFile.Read(fixture.DefaultSarif).RuleIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Pr_together_with_title_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, "--pr cannot be combined", "--pr", "7", "--title", "feat: x");
    }

    [Fact]
    public async Task Pr_together_with_body_file_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "text\n", Token);

        await AssertUsageErrorAsync(fixture, "--pr cannot be combined", "--pr", "7", "--body-file", body);
    }

    [Fact]
    public async Task An_unknown_point_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, "--point must be", "--point", "whenever");
    }

    [Fact]
    public async Task A_body_file_that_does_not_exist_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string missing = Path.Combine(fixture.SideDirectory, "missing.md");

        await AssertUsageErrorAsync(fixture, "--body-file not found", "--title", "feat: x", "--body-file", missing);
    }

    [Fact]
    public async Task A_body_file_that_is_a_directory_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, "--body-file not found", "--title", "feat: x", "--body-file", fixture.SideDirectory);
    }

    [Fact]
    public async Task A_body_file_without_read_permission_is_a_usage_errorAsync()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process reads any file");
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = Path.Combine(fixture.SideDirectory, "locked.md");
        await File.WriteAllTextAsync(body, "text\n", Token);
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("the test removes unix permissions");
        }

        File.SetUnixFileMode(body, UnixFileMode.None);

        await AssertUsageErrorAsync(fixture, "--body-file could not be read", "--title", "feat: x", "--body-file", body);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    public async Task A_pr_that_is_not_a_positive_number_is_a_usage_errorAsync(string number)
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, "--pr must be a positive number", "--pr", number);
    }

    [Theory]
    [InlineData("--base=-x", "--base must name a ref")]
    [InlineData("--head=-x", "--head must name a ref")]
    [InlineData("--branch=-x", "--branch must name a ref")]
    public async Task A_ref_option_that_starts_with_a_dash_is_a_usage_errorAsync(string option, string message)
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, message, option);
    }

    [Fact]
    public async Task An_empty_base_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, "--base must name a ref", "--base", string.Empty);
    }

    [Fact]
    public async Task Outside_a_git_repository_the_run_fails_with_SYG_NOREPOAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "sy11a-git-test-norepo-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        try
        {
            GitRun run = await InProcessGit.RunAsync(directory, gh: null, Token, "check");

            Assert.True(run.ExitCode is 2, run.Describe());
            Assert.Contains("SYG-NOREPO", run.Output, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(directory, "artifacts")), run.Describe());
            Assert.Equal("sarif: none (the root of the repository is unknown)", ReportRefusal.LastLine(run.Output));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_repository_without_a_default_base_fails_with_SYG_BASEAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-BASE", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_base_that_names_nothing_fails_with_SYG_GITAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check", "--base", "origin/no-such-branch");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-GIT", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("local-ci")]
    [InlineData(null)]
    [InlineData("merge")]
    public async Task Where_the_pull_request_exists_an_offline_github_fails_with_SYG_GHAsync(string? point)
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));
        string[] arguments = point is null ? ["--pr", "7"] : ["--pr", "7", "--point", point];

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, ["check", .. arguments]);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-GH", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
        CliAsserts.OnlyPullRequestReads(gh);
    }

    [Theory]
    [InlineData("pre-push")]
    [InlineData("pre-create")]
    public async Task Before_the_pull_request_exists_an_offline_github_does_not_fail_the_runAsync(string point)
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--pr", "7", "--point", point, "--base", "origin/master");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(SarifFile.Read(fixture.DefaultSarif).ProblemIds);
        CliAsserts.OnlyPullRequestReads(gh);
    }

    [Fact]
    public async Task A_pull_request_that_gh_does_not_know_fails_with_SYG_PR_at_every_pointAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        StubGh gh = StubGh.NotFound(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun localCi = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--pr", "99", "--point", "local-ci");

        Assert.True(localCi.ExitCode is 2, localCi.Describe());
        Assert.Contains("SYG-PR", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);

        GitRun prePush = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--pr", "99", "--point", "pre-push");

        Assert.True(prePush.ExitCode is 2, prePush.Describe());
        Assert.Contains("SYG-PR", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
        CliAsserts.OnlyPullRequestReads(gh);
    }

    [Fact]
    public async Task A_pull_request_that_gh_answers_checks_clean_with_the_pull_request_base_as_the_comparisonAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "release");
        _ = await fixture.CommitFileAsync("release.txt", "r\n", "chore: release base", Token);
        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "release");
        string releaseSha = (await fixture.GitAsync(Token, "rev-parse", "origin/release")).Trim();
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.CommitFileAsync("src/a.txt", "a\n", "feat: add a", Token);
        StubGh gh = StubGh.Answering(Path.Combine(fixture.SideDirectory, "stub"), baseRefName: "release");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--pr", "7", "--point", "local-ci");

        Assert.True(run.ExitCode is 0, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Empty(sarif.ProblemIds);
        Assert.Equal("origin/release", sarif.BaseRef);
        Assert.Equal(releaseSha, sarif.BaseSha);
        CliAsserts.OnlyPullRequestReads(gh);
    }

    private const string ClosingTitle = "fix(policy): fix #105 open";

    private const string ClosingPullRequestJson =
        "{\"number\":106,\"title\":\"" + ClosingTitle + "\",\"body\":\"What and how verified.\",\"baseRefName\":\"master\","
        + "\"headRefName\":\"feature/x\",\"state\":\"OPEN\"}";

    private static StubGh ClosingGh(GitFixture fixture, string apiOutput)
        => StubGh.Routing(Path.Combine(fixture.SideDirectory, "stub"), ClosingPullRequestJson, apiOutput);

    private static async Task<string> BodyFileAsync(GitFixture fixture)
    {
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "What and how verified.\n", Token);
        return body;
    }

    [Fact]
    public async Task S2_a_title_that_closes_a_pull_request_is_SYG0112_at_local_ci_and_exits_1Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        StubGh gh = ClosingGh(fixture, "{\"number\":105,\"pull_request\":{\"url\":\"u\"}}");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--point", "local-ci", "--pr", "106");

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Contains("SYG0112", sarif.RuleIds, StringComparer.Ordinal);
        Assert.Empty(sarif.ProblemIds);
        Assert.Contains(["api", "repos/{owner}/{repo}/issues/105"], gh.Calls, new CallComparer());
    }

    [Fact]
    public async Task A_closing_keyword_that_names_an_issue_exits_0_at_local_ciAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        StubGh gh = ClosingGh(fixture, "{\"number\":105,\"title\":\"an issue\"}");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--point", "local-ci", "--pr", "106");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.DoesNotContain("SYG0112", SarifFile.Read(fixture.DefaultSarif).RuleIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task S2_with_gh_offline_SYG0112_is_not_checked_at_pre_push_and_the_run_exits_0Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = await BodyFileAsync(fixture);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--point", "pre-push", "--title", ClosingTitle, "--body-file", body);

        Assert.True(run.ExitCode is 0, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Contains("SYG0112", sarif.NotCheckedRuleIds, StringComparer.Ordinal);
        Assert.DoesNotContain("SYG0112", sarif.RuleIds, StringComparer.Ordinal);
        Assert.Empty(sarif.ProblemIds);
    }

    [Fact]
    public async Task S2_with_gh_offline_and_the_pull_request_named_SYG0112_is_not_checked_at_pre_pushAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--point", "pre-push", "--pr", "106");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Contains("SYG0112", SarifFile.Read(fixture.DefaultSarif).NotCheckedRuleIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task S2_with_gh_offline_at_local_ci_exits_2_with_SYG_GHAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = await BodyFileAsync(fixture);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--point", "local-ci", "--title", ClosingTitle, "--body-file", body);

        Assert.True(run.ExitCode is 2, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Contains("SYG-GH", sarif.ProblemIds, StringComparer.Ordinal);
        Assert.DoesNotContain("SYG0112", sarif.RuleIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_closing_keyword_off_the_default_branch_is_an_advisory_and_gh_is_not_asked_about_the_numberAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "release");
        _ = await fixture.CommitFileAsync("release.txt", "r\n", "chore: release base", Token);
        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "release");
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.CommitFileAsync("src/a.txt", "a\n", "feat: add a", Token);
        _ = await fixture.GitAsync(Token, "remote", "set-head", "origin", "master");
        string pullRequest = ClosingPullRequestJson.Replace("\"baseRefName\":\"master\"", "\"baseRefName\":\"release\"", StringComparison.Ordinal);
        StubGh gh = StubGh.Routing(Path.Combine(fixture.SideDirectory, "stub"), pullRequest, "{\"number\":105,\"pull_request\":{\"url\":\"u\"}}");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--point", "local-ci", "--pr", "106");

        Assert.True(run.ExitCode is 0, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.DoesNotContain("SYG0112", sarif.RuleIds, StringComparer.Ordinal);
        (string kind, string message) = Assert.Single(sarif.AdvisoryRows);
        Assert.Equal("closing-non-default", kind);
        Assert.Contains("release", message, StringComparison.Ordinal);
        Assert.DoesNotContain(gh.Calls, static call => call[0] is "api");
    }

    [Fact]
    public async Task A_default_branch_that_git_only_guessed_gives_no_advisory_and_gh_is_askedAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "release");
        _ = await fixture.CommitFileAsync("release.txt", "r\n", "chore: release base", Token);
        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "release");
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.CommitFileAsync("src/a.txt", "a\n", "feat: add a", Token);
        string pullRequest = ClosingPullRequestJson.Replace("\"baseRefName\":\"master\"", "\"baseRefName\":\"release\"", StringComparison.Ordinal);
        StubGh gh = StubGh.Routing(Path.Combine(fixture.SideDirectory, "stub"), pullRequest, "{\"number\":105,\"pull_request\":{\"url\":\"u\"}}");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--point", "local-ci", "--pr", "106");

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Contains("SYG0112", sarif.RuleIds, StringComparer.Ordinal);
        Assert.Empty(sarif.AdvisoryRows);
    }

    private sealed class CallComparer : IEqualityComparer<IReadOnlyList<string>>
    {
        public bool Equals(IReadOnlyList<string>? x, IReadOnlyList<string>? y)
            => x is not null && y is not null && x.SequenceEqual(y, StringComparer.Ordinal);

        public int GetHashCode(IReadOnlyList<string> obj) => obj.Count;
    }

    [Fact]
    public async Task The_check_does_not_change_the_repositoryAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string refsBefore = await fixture.GitAsync(Token, "for-each-ref", "--format=%(refname) %(objectname)");
        string headBefore = await fixture.GitAsync(Token, "rev-parse", "HEAD");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(refsBefore, await fixture.GitAsync(Token, "for-each-ref", "--format=%(refname) %(objectname)"));
        Assert.Equal(headBefore, await fixture.GitAsync(Token, "rev-parse", "HEAD"));
    }

    [Fact]
    public async Task A_pull_request_from_a_master_checkout_is_checked_on_its_head_branch_not_on_masterAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        StubGh gh = StubGh.Answering(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--pr", "7", "--point", "local-ci");

        Assert.True(run.ExitCode is 0, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.DoesNotContain("SYG0101", sarif.RuleIds, StringComparer.Ordinal);
        Assert.Empty(sarif.ProblemIds);
    }

    [Fact]
    public async Task A_pull_request_on_a_detached_head_is_checked_on_its_head_branchAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "--detach");
        StubGh gh = StubGh.Answering(Path.Combine(fixture.SideDirectory, "stub"));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--pr", "7", "--point", "local-ci");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.DoesNotContain("SYG0101", SarifFile.Read(fixture.DefaultSarif).RuleIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task The_base_of_the_pull_request_is_the_comparison_baseAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        string masterSha = (await fixture.GitAsync(Token, "rev-parse", "origin/master")).Trim();
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "release");
        _ = await fixture.CommitFileAsync("release.txt", "r\n", "chore: release base", Token);
        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "release");
        string releaseSha = (await fixture.GitAsync(Token, "rev-parse", "origin/release")).Trim();
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.CommitFileAsync("src/a.txt", "a\n", "feat: add a", Token);
        StubGh gh = StubGh.Answering(Path.Combine(fixture.SideDirectory, "stub"), baseRefName: "release");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--pr", "7", "--point", "local-ci");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.NotEqual(masterSha, releaseSha, StringComparer.Ordinal);
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Equal("origin/release", sarif.BaseRef);
        Assert.Equal(releaseSha, sarif.BaseSha);
        CliAsserts.OnlyPullRequestReads(gh);
    }

    [Fact]
    public async Task S2_a_title_that_closes_a_pull_request_is_SYG0112_on_the_title_end_to_endAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        const string title = "fix(policy): fix #105 open";
        const string pullRequest = "{\"number\":106,\"title\":\"" + title + "\",\"body\":\"What and how verified.\",\"baseRefName\":\"master\","
            + "\"headRefName\":\"feature/x\",\"state\":\"OPEN\"}";
        StubGh gh = StubGh.Routing(Path.Combine(fixture.SideDirectory, "stub"), pullRequest, "{\"number\":105,\"pull_request\":{\"url\":\"u\"}}");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh, Token, "check", "--point", "local-ci", "--pr", "106");

        Assert.True(run.ExitCode is 1, run.Describe());
        (string ruleId, string? subject, int? subjectLine, string? fixSafety) = SarifFile.Read(fixture.DefaultSarif).FirstResult;
        Assert.Equal("SYG0112", ruleId);
        Assert.Equal("title", subject);
        Assert.Equal(1, subjectLine);
        Assert.Equal("safe", fixSafety);
    }
}
