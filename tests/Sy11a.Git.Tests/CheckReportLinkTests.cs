namespace Sy11a.Git.Tests;

/// <summary>
/// <c>sy11a-git check</c> writes its SARIF through the shared link-safe write (#794): a fresh clone gets the default directories made by
/// the write, a link inside the tree on the report path is refused (SY-WORKSPACE, <c>sarif: none (...)</c>, exit 2) for the default
/// path and an explicit <c>-o</c> alike, and an explicit <c>-o</c> wholly outside the tree is written.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class CheckReportLinkTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_fresh_clone_gets_the_default_report_directories_made_by_the_writeAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        string artifacts = Path.Combine(fixture.WorkDirectory, "artifacts");
        string expected = Path.Combine(artifacts, "sy11a-git", "check.sarif");
        Assert.False(Directory.Exists(artifacts));

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.True(File.Exists(expected), run.Describe());
        Assert.Equal("sarif: " + expected, ReportRefusal.LastLine(run.Output));
    }

    [Fact]
    public async Task A_link_at_artifacts_inside_the_tree_is_refused_and_nothing_goes_through_itAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        using LinkLab lab = LinkLab.Over(fixture.WorkDirectory, "dir-link {R}/artifacts -> {O}");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check");

        ReportRefusal.AssertLinkRefused(lab, "sy11a-git", run.ExitCode, run.Output, run.Error);
    }

    [Fact]
    public async Task A_link_at_the_tool_directory_inside_the_tree_is_refusedAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        using LinkLab lab = LinkLab.Over(fixture.WorkDirectory, "dir-link {R}/artifacts/sy11a-git -> {O}");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check");

        ReportRefusal.AssertLinkRefused(lab, "sy11a-git", run.ExitCode, run.Output, run.Error);
    }

    [Fact]
    public async Task An_explicit_relative_output_through_a_link_inside_the_tree_is_refusedAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        using LinkLab lab = LinkLab.Over(fixture.WorkDirectory, "dir-link {R}/reports -> {O}");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check", "-o", Path.Combine("reports", "r.sarif"));

        ReportRefusal.AssertLinkRefused(lab, "sy11a-git", run.ExitCode, run.Output, run.Error);
    }

    [Fact]
    public async Task An_explicit_absolute_output_wholly_outside_the_tree_is_writtenAsync()
    {
        using GitFixture fixture = await GitFixture.FeatureBranchWithCommitAsync(Token);
        using TempDirectory outside = new();
        string output = outside.Combine("out", "r.sarif");

        GitRun run = await InProcessGit.RunAsync(fixture.WorkDirectory, gh: null, Token, "check", "--output", output);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.True(File.Exists(output), run.Describe());
        Assert.Equal("sarif: " + output, ReportRefusal.LastLine(run.Output));
        Assert.False(Directory.Exists(Path.Combine(fixture.WorkDirectory, "artifacts")));
    }
}
