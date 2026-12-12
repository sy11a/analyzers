namespace Sy11a.Git.Tests;

/// <summary>
/// SYG0113 as a process (0010 R-066): a real repository with a real <c>.slnx</c>, where a commit that adds a project the
/// solution does not list is exit 1, the same project listed is exit 0, and a solution with a DTD is exit 2.
/// </summary>
public sealed class ProjectInSolutionCliTests
{
    private const string NewProject = "src/New/New.csproj";

    private const string Csproj = "<Project Sdk=\"Microsoft.NET.Sdk\" />\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<GitFixture> BranchAddingNewProjectAsync(string solution)
    {
        GitFixture fixture = await GitFixture.FeatureBranchAsync(Token);

        // The build output of the new project is ignored, so SYG0114 (R-068) stays out of these runs.
        _ = await fixture.CommitFileAsync(".gitignore", "bin/\nobj/\n", "chore: ignore the build output", Token);
        _ = await fixture.CommitFileAsync("App.slnx", solution, "build: add the solution", Token);
        _ = await fixture.CommitFileAsync(NewProject, Csproj, "feat: add the new project", Token);
        return fixture;
    }

    private static string Slnx(params string[] paths)
        => "<Solution>\n" + string.Concat(paths.Select(static path => "  <Project Path=\"" + path + "\" />\n")) + "</Solution>\n";

    [Fact]
    public async Task A_commit_that_adds_an_unlisted_project_is_SYG0113_and_exit_1Async()
    {
        using GitFixture fixture = await BranchAddingNewProjectAsync(Slnx("src/App/App.csproj"));

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        (string ruleId, string? subject, _, string? fixSafety) = sarif.FirstResult;
        Assert.Equal("SYG0113", ruleId);
        Assert.Equal(NewProject, subject);
        Assert.Equal("safe", fixSafety);
        Assert.Contains("is a new project that no solution lists", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_commit_with_the_project_listed_is_exit_0Async()
    {
        using GitFixture fixture = await BranchAddingNewProjectAsync(Slnx("src/App/App.csproj", NewProject));

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(0, SarifFile.Read(fixture.DefaultSarif).ResultCount);
    }

    [Fact]
    public async Task A_solution_with_an_external_entity_is_SYG_SOLUTION_and_exit_2Async()
    {
        const string Xxe = "<?xml version=\"1.0\"?>\n<!DOCTYPE Solution [<!ENTITY x SYSTEM \"file:///etc/passwd\">]>\n"
            + "<Solution>\n  <Project Path=\"src/New/New.csproj\">&x;</Project>\n</Solution>\n";
        using GitFixture fixture = await BranchAddingNewProjectAsync(Xxe);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 2, run.Describe());
        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        Assert.Contains("SYG-SOLUTION", sarif.ProblemIds, StringComparer.Ordinal);
        Assert.Contains("DTD is prohibited", sarif.Text, StringComparison.Ordinal);
    }
}
