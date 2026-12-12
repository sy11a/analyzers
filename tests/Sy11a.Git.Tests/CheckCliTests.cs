using System.Text.Json;

namespace Sy11a.Git.Tests;

/// <summary>
/// <c>sy11a-git check</c> as a process (0010 R-001, R-002, R-003, R-010, R-011): exit codes, the SARIF report and the usage errors.
/// No test reaches the network or the real gh; the rows that need a stub <c>gh</c> run in this process
/// (CheckInProcessTests), because the ownership check of gh (#1042) refuses a user-owned stub unless the in-process
/// ownership seam answers it, and a child process cannot carry the seam.
/// </summary>
public sealed class CheckCliTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_clean_check_exits_0_and_writes_sarif_at_the_default_pathAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.True(File.Exists(fixture.DefaultSarif), run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Equal("sy11a-git", sarif.ToolName);
        Assert.Equal(0, sarif.ResultCount);
        Assert.Empty(sarif.ProblemIds);
        Assert.Contains("sarif: ", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_output_option_moves_the_sarif_fileAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string output = Path.Combine(fixture.SideDirectory, "out", "r.sarif");

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--output", output);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.True(File.Exists(output), run.Describe());
        Assert.False(File.Exists(fixture.DefaultSarif));
    }

    [Fact]
    public async Task The_report_carries_no_projects_and_no_target_frameworksAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Empty(sarif.ProjectAndFrameworkValues);
        Assert.DoesNotContain("\"sy11a.projects\":[\"", sarif.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"sy11a.targetFrameworks\":[\"", sarif.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_planned_pull_request_text_from_title_and_body_file_checks_cleanAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "What and how verified.\n", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--title", "feat: add a", "--body-file", body, "--point", "pre-create");

        Assert.True(run.ExitCode is 0, run.Describe());
    }

    [Fact]
    public async Task A_body_release_please_cannot_parse_is_SYG0103_where_the_repository_uses_release_pleaseAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync(".release-please/config.json", "{}\n", "chore: release-please config", Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "First line of the body.\nSecond line.\n`Sy11a.Lint( is quoted without its closing parenthesis\n", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--point", "pre-create", "--title", "fix: x", "--body-file", body);

        Assert.True(run.ExitCode is 1, run.Describe());
        (string ruleId, string? subject, int? subjectLine, string? fixSafety) = SarifFile.Read(fixture.DefaultSarif).FirstResult;
        Assert.Equal("SYG0103", ruleId);
        Assert.Equal("body", subject);
        Assert.Equal(3, subjectLine);
        Assert.Equal("safe", fixSafety);
    }

    [Fact]
    public async Task A_body_of_ten_thousand_lines_is_SYG0103_and_the_process_does_not_crashAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync(".release-please/config.json", "{}\n", "chore: release-please config", Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllLinesAsync(body, Enumerable.Range(1, 10_000).Select(static n => "line " + n.ToString(System.Globalization.CultureInfo.InvariantCulture)), Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--point", "pre-create", "--title", "fix: x", "--body-file", body);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal("SYG0103", SarifFile.Read(fixture.DefaultSarif).FirstResult.RuleId);
    }

    [Fact]
    public async Task The_same_body_passes_where_the_repository_has_no_release_please_configAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "First line of the body.\nSecond line.\n`Sy11a.Lint( is quoted without its closing parenthesis\n", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--point", "pre-create", "--title", "fix: x", "--body-file", body);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(0, SarifFile.Read(fixture.DefaultSarif).ResultCount);
    }

    [Fact]
    public async Task A_branch_and_a_title_that_miss_the_dialect_are_SYG0101_and_SYG0102Async()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "wip");
        _ = await fixture.CommitFileAsync("src/a.txt", "a\n", "feat: add a", Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "What and how verified.\n", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--point", "pre-create", "--title", "update", "--body-file", body);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Contains("SYG0101", sarif.RuleIds, StringComparer.Ordinal);
        Assert.Contains("SYG0102", sarif.RuleIds, StringComparer.Ordinal);
        Assert.Empty(sarif.ProblemIds);
    }

    [Fact]
    public async Task A_conventional_branch_and_a_conventional_title_exit_0Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "What and how verified.\n", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--point", "pre-create", "--title", "feat: x", "--body-file", body);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(0, SarifFile.Read(fixture.DefaultSarif).ResultCount);
    }

    [Fact]
    public async Task A_commit_with_a_session_trailer_is_SYG0108_on_the_commit_subjectAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string sha = await fixture.CommitFileAsync("src/b.txt", "b\n", "feat: add b\n\nClaude-Session: https://claude.ai/code/session_x", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 1, run.Describe());
        (string ruleId, string? subject, int? subjectLine, string? fixSafety) = SarifFile.Read(fixture.DefaultSarif).FirstResult;
        Assert.Equal("SYG0108", ruleId);
        Assert.Equal("commit:" + sha, subject);
        Assert.Equal(3, subjectLine);
        Assert.Equal("safe", fixSafety);
    }

    [Fact]
    public async Task A_commit_held_by_a_remote_tracking_ref_is_SYG0108_that_needs_the_operatorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string sha = await fixture.CommitFileAsync("src/b.txt", "b\n", "feat: add b\n\nClaude-Session: https://claude.ai/code/session_x", Token);
        _ = await fixture.GitAsync(Token, "update-ref", "refs/remotes/origin/x", sha);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        (string ruleId, string? subject, _, string? fixSafety) = sarif.FirstResult;
        Assert.Equal("SYG0108", ruleId);
        Assert.Equal("commit:" + sha, subject);
        Assert.Equal("needs-operator", fixSafety);
        using JsonDocument document = JsonDocument.Parse(sarif.Text);
        JsonElement properties = document.RootElement.GetProperty("runs")[0].GetProperty("results")[0].GetProperty("properties");
        Assert.True(properties.GetProperty("sy11a.fix.sharedRef").GetBoolean());
    }

    [Fact]
    public async Task A_human_co_author_trailer_exits_0Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync("src/b.txt", "b\n", "feat: add b\n\nCo-Authored-By: Jane Doe <jane@example.com>", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(0, SarifFile.Read(fixture.DefaultSarif).ResultCount);
    }

    [Fact]
    public async Task Pr_together_with_title_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, "--pr", "7", "--title", "feat: x");
    }

    [Fact]
    public async Task Pr_together_with_body_file_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "text\n", Token);

        await AssertUsageErrorAsync(fixture, "--pr", "7", "--body-file", body);
    }

    [Fact]
    public async Task An_unknown_point_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, "--point", "whenever");
    }

    [Fact]
    public async Task A_body_file_that_does_not_exist_is_a_usage_errorAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, "--title", "feat: x", "--body-file", Path.Combine(fixture.SideDirectory, "missing.md"));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    public async Task A_pr_that_is_not_a_positive_number_is_a_usage_errorAsync(string number)
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        await AssertUsageErrorAsync(fixture, "--pr", number);
    }

    [Fact]
    public async Task Outside_a_git_repository_the_run_writes_no_default_sarif_and_says_whyAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "sy11a-git-test-norepo-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        try
        {
            GitRun run = await GitTool.RunAsync(directory, environment: null, Token, "check");

            Assert.True(run.ExitCode is 2, run.Describe());
            Assert.Contains("SYG-NOREPO", run.Output, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(directory, "artifacts")), run.Describe());
            Assert.Equal("sarif: none (the root of the repository is unknown)", LastLineOf(run.Output));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Outside_a_git_repository_a_fully_qualified_output_is_still_writtenAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "sy11a-git-test-norepo-" + Guid.NewGuid().ToString("N"));
        string output = Path.Combine(directory + "-out", "out", "r.sarif");
        _ = Directory.CreateDirectory(directory);
        try
        {
            GitRun run = await GitTool.RunAsync(directory, environment: null, Token, "check", "--output", output);

            Assert.True(run.ExitCode is 2, run.Describe());
            Assert.Contains("SYG-NOREPO", SarifFile.Read(output).ProblemIds, StringComparer.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(directory, "artifacts")), run.Describe());
            Assert.Contains("sarif: " + output, run.Output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            Directory.Delete(directory + "-out", recursive: true);
        }
    }

    // The root is looked up even on a refused command line (#879): a usage
    // error run from a subfolder reports under the repository it is in, and
    // the subfolder itself stays clean.
    [Fact]
    public async Task A_usage_error_from_a_subfolder_reports_at_the_work_tree_rootAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string sub = Path.Combine(fixture.WorkDirectory, "sub");
        _ = Directory.CreateDirectory(sub);

        GitRun run = await GitTool.RunAsync(sub, environment: null, Token, "check", "--pr", "7", "--title", "feat: x");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-USAGE", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(sub, "artifacts")), run.Describe());
    }

    // The last line of stdout, without its line break.
    private static string LastLineOf(string output)
        => output.TrimEnd('\r', '\n').Split('\n')[^1].TrimEnd('\r');

    [Fact]
    public async Task A_repository_without_a_default_base_fails_with_SYG_BASEAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-BASE", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_base_that_names_nothing_fails_with_SYG_GITAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--base", "origin/no-such-branch");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-GIT", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task The_check_does_not_change_the_repositoryAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string refsBefore = await fixture.GitAsync(Token, "for-each-ref", "--format=%(refname) %(objectname)");
        string headBefore = await fixture.GitAsync(Token, "rev-parse", "HEAD");

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(refsBefore, await fixture.GitAsync(Token, "for-each-ref", "--format=%(refname) %(objectname)"));
        Assert.Equal(headBefore, await fixture.GitAsync(Token, "rev-parse", "HEAD"));
    }

    [Theory]
    [InlineData("--base=-x", null)]
    [InlineData("--head=-x", null)]
    [InlineData("--branch=-x", null)]
    [InlineData("--base", "")]
    public async Task A_ref_option_that_is_empty_or_starts_with_a_dash_is_a_usage_errorAsync(string option, string? value)
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string[] arguments = value is null ? [option] : [option, value];

        await AssertUsageErrorAsync(fixture, arguments);
    }

    [Fact]
    public async Task An_unknown_option_of_check_exits_2_and_names_the_optionAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--bogus-opt");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("--bogus-opt", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_subcommand_exits_2Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "bogus");

        Assert.True(run.ExitCode is 2, run.Describe());
    }

    private static async Task AssertUsageErrorAsync(GitFixture fixture, params string[] arguments)
        => CliAsserts.UsageError(await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, ["check", .. arguments]), fixture);
}
