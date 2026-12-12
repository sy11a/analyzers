namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>sy11a-arch pack</c> through the tool on an MSBuild-loaded solution with a real git history: sections 5 and 6 as the user sees them.
/// </summary>
public sealed class PackSectionsCliTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pack_OfACoupledFileListsThePairWithTheTouchedFileFirstAndTheProjectLineAsync()
    {
        using TempDirectory directory = new();
        string solution = await ReportFixtures.CouplingRepositoryAsync(directory, ReportFixtures.Clean, git: true, Token);

        CommandRun a = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/A.cs", "--target", solution);
        CommandRun b = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/B.cs", "--target", solution);

        Assert.True(a.ExitCode is 0 && b.ExitCode is 0, a.Describe() + b.Describe());
        string bodyA = a.Output.ReplaceLineEndings("\n").Split('\n', 2)[1];
        string bodyB = b.Output.ReplaceLineEndings("\n").Split('\n', 2)[1];
        Assert.Contains("## Change coupling\n- App/A.cs <-> App/B.cs: 100% over 6 shared revisions\n## Structure\n- project App: Ca 0, Ce ", bodyA, StringComparison.Ordinal);
        Assert.Contains("## Change coupling\n- App/B.cs <-> App/A.cs: 100% over 6 shared revisions\n## Structure\n- project App: Ca 0, Ce ", bodyB, StringComparison.Ordinal);
        Assert.DoesNotContain("project Lib", bodyA, StringComparison.Ordinal);
        Assert.DoesNotContain("## Metrics", bodyA, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_PrintsTheSameBytesTwiceWithAGitHistoryAsync()
    {
        using TempDirectory directory = new();
        string solution = await ReportFixtures.CouplingRepositoryAsync(directory, ReportFixtures.Clean, git: true, Token);

        CommandRun first = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/A.cs", "--target", solution);
        CommandRun second = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/A.cs", "--target", solution);

        Assert.True(first.ExitCode is 0 && second.ExitCode is 0, first.Describe() + second.Describe());
        Assert.Equal(first.Output, second.Output);
    }

    [Fact]
    public async Task Pack_WithoutGitSaysGitUnavailableInSectionFiveAsync()
    {
        using TempDirectory directory = new();
        string solution = await ReportFixtures.CouplingRepositoryAsync(directory, ReportFixtures.Clean, git: false, Token);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/A.cs", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Contains("## Change coupling\n- change coupling: git unavailable\n## Structure\n", run.Output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }
}
