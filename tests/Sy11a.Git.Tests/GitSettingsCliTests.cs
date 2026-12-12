namespace Sy11a.Git.Tests;

/// <summary>
/// <c>sy11a-git check</c> as a process with a settings file (0010 R-020): a file with a problem is exit 2 before the change
/// is read, a moved value is exit 0 with its header line in the report.
/// </summary>
public sealed class GitSettingsCliTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string SettingsFile = "sy11a-analyzers.json";

    // The settings file with the given git section (a JSON object text).
    private static string Settings(string gitSection) => "{ \"schemaVersion\": 1, \"git\": " + gitSection + " }";

    [Fact]
    public async Task An_unknown_key_is_exit_2_with_SY_SETTINGSAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync(SettingsFile, Settings("{ \"typo\": true }") + "\n", "chore: settings", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-SETTINGS", run.Output, StringComparison.Ordinal);
        Assert.Contains("git.typo", run.Output, StringComparison.Ordinal);
        Assert.Contains("SY-SETTINGS", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_moved_large_blob_limit_is_exit_0_with_its_header_lineAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync(SettingsFile, Settings("{ \"largeBlobBytes\": 2097152 }") + "\n", "chore: settings", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Contains("large blob 1048576 → 2097152 bytes", run.Output, StringComparison.Ordinal);
        Assert.Contains("\"sy11a.settings\"", SarifFile.Read(fixture.DefaultSarif).Text, StringComparison.Ordinal);
        Assert.Contains("git.largeBlobBytes", SarifFile.Read(fixture.DefaultSarif).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_settings_file_the_report_has_no_settings_lineAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.DoesNotContain("large blob", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Release_please_false_in_a_repository_with_a_config_is_exit_2Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync(".release-please/config.json", "{}\n", "chore: release-please config", Token);
        _ = await fixture.CommitFileAsync(SettingsFile, Settings("{ \"releasePlease\": false }") + "\n", "chore: settings", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-SETTINGS", run.Output, StringComparison.Ordinal);
        Assert.Contains("SY-SETTINGS", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task An_uncommitted_settings_file_is_ignoredAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        await File.WriteAllTextAsync(fixture.CreatedPath(SettingsFile), Settings("{ \"typo\": true }"), Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.DoesNotContain("SY-SETTINGS", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_committed_release_please_false_ignores_an_uncommitted_configAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync(SettingsFile, Settings("{ \"releasePlease\": false }") + "\n", "chore: settings", Token);
        await File.WriteAllTextAsync(fixture.CreatedPath(".release-please/config.json"), "{}\n", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Contains("release please auto → false", run.Output, StringComparison.Ordinal);
        string sarif = SarifFile.Read(fixture.DefaultSarif).Text;
        Assert.Contains("\"sy11a.settings\"", sarif, StringComparison.Ordinal);
        Assert.Contains("git.releasePlease", sarif, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_split_list_is_exit_2_with_the_key_pathAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync(SettingsFile, Settings("{ \"splitCodeAndText\": { \"code\": [], \"text\": [\"docs/**\"] } }") + "\n", "chore: settings", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("git.splitCodeAndText.code", run.Output, StringComparison.Ordinal);
        Assert.Contains("SY-SETTINGS", SarifFile.Read(fixture.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task An_explicit_release_please_true_without_a_config_runs_SYG0103Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        _ = await fixture.CommitFileAsync(SettingsFile, Settings("{ \"releasePlease\": true }") + "\n", "chore: settings", Token);
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "First line of the body.\nSecond line.\n`Sy11a.Lint( is quoted without its closing parenthesis\n", Token);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check", "--point", "pre-create", "--title", "fix: x", "--body-file", body);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal("SYG0103", SarifFile.Read(fixture.DefaultSarif).FirstResult.RuleId);
    }

    [Fact]
    public async Task A_localised_git_without_a_settings_file_is_exit_0Async()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        Dictionary<string, string> german = new(StringComparer.Ordinal)
        {
            ["LC_ALL"] = "de_DE.utf8",
            ["LANGUAGE"] = "de",
        };

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, german, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.DoesNotContain("SY-SETTINGS", run.Output, StringComparison.Ordinal);
    }
}
