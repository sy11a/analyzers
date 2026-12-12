namespace Sy11a.Git.Tests;

/// <summary>
/// The settings file of the repository as the head commit holds it (0010 R-020, issue #975): a symbolic link under the file's
/// name is refused and never read as the text it points at - the "content" of a link is its target path, and a checkout would
/// follow it, possibly out of the repository. The refusal is the problem of the settings (SY-SETTINGS, exit 2).
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class SettingsFileLinkTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_settings_file_that_is_a_symbolic_link_is_refused_and_not_read_as_textAsync()
    {
        using GitFixture fixture = await LinkedSettingsAsync();

        (GitRun run, SarifFile sarif) = await CheckAsync(fixture, "fix: x");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-SETTINGS", sarif.ProblemIds, StringComparer.Ordinal);
        Assert.Empty(sarif.RuleIds);
        Assert.Contains("the settings of the head commit could not be read", sarif.Text, StringComparison.Ordinal);
        Assert.Contains("a symbolic link is not read as file content", sarif.Text, StringComparison.Ordinal);
    }

    // A repository whose head holds a symbolic link under the name of the settings file.
    private static async Task<GitFixture> LinkedSettingsAsync()
    {
        GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        _ = File.CreateSymbolicLink(Path.Combine(fixture.WorkDirectory, "sy11a-analyzers.json"), "settings.json");
        _ = await fixture.GitAsync(Token, "add", "-A");
        _ = await fixture.CommitAsync("chore: the settings are a link", Token);
        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "master");
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.CommitFileAsync("catalog/rules.json", "{ \"schemaVersion\": 1, \"rules\": [] }\n", "chore: catalog", Token);
        return fixture;
    }

    private static async Task<(GitRun Run, SarifFile Sarif)> CheckAsync(GitFixture fixture, string title)
    {
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "A body.\n", Token);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));
        GitRun run = await InProcessGit.RunAsync(
            fixture.WorkDirectory,
            gh,
            Token,
            "check",
            "--title",
            title,
            "--body-file",
            body,
            "--point",
            "pre-create",
            "--branch",
            "feature/x",
            "--head",
            "HEAD",
            "--base",
            "origin/master");
        return (run, SarifFile.Read(Path.Combine(fixture.WorkDirectory, "artifacts", "sy11a-git", "check.sarif")));
    }
}
