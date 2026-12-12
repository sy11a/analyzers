namespace Sy11a.Arch.Tests;

/// <summary>
/// The <c>--workspace</c> tests of <see cref="ArchWorkspaceQueryTests"/> that run the command with the workspace (or another directory) as the current directory:
/// no path is printed, and nothing is written in the repository.
/// </summary>
[Collection(CurrentDirectoryCollection.Name)]
public sealed class ArchWorkspaceCurrentDirectoryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("pack")]
    [InlineData("pack-diff")]
    [InlineData("rules")]
    [InlineData("similar")]
    [InlineData("refs")]
    public async Task Workspace_ReadsTheWorkspaceManifestAndPrintsTheProfileHeaderAndNoPathAsync(string name)
    {
        using WorkspaceScenario scenario = await ArchWorkspaceQueryTests.CreateAsync();
        IReadOnlyList<string> before = scenario.Fixture.RepositoryListing();

        // The current directory is the workspace: nothing may come from it.
        CommandRun run = await WorkspaceRunner.RunInAsync(scenario.Workspace, Token, ArchWorkspaceQueryTests.Arguments(name, scenario));

        Assert.True(run.ExitCode is 0, run.Describe());
        string header = run.Output.ReplaceLineEndings("\n").Split('\n')[0];
        Assert.StartsWith("<!-- sy11a-arch pack ", header, StringComparison.Ordinal);
        Assert.EndsWith(" | profile | semantic: not built -->", header, StringComparison.Ordinal);
        if (name is "pack-diff")
        {
            int diff = header.IndexOf(" | diff base ", StringComparison.Ordinal);
            Assert.True(diff > 0 && diff < header.IndexOf(" | profile", StringComparison.Ordinal), run.Describe());
        }
        else
        {
            Assert.DoesNotContain(" | diff", header, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(scenario.Repository, run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(scenario.Workspace, run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("SY-POLICYVERSION", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("SY-MANIFEST", run.Error, StringComparison.Ordinal);
        Assert.Equal(before, scenario.Fixture.RepositoryListing());
    }

    [Theory]
    [InlineData("pack")]
    [InlineData("pack-diff")]
    [InlineData("rules")]
    public async Task Workspace_PrintsTheRulesOfTheWorkspaceManifestAsync(string name)
    {
        using WorkspaceScenario scenario = await ArchWorkspaceQueryTests.CreateAsync();

        CommandRun run = await WorkspaceRunner.RunInAsync(scenario.Workspace, Token, ArchWorkspaceQueryTests.Arguments(name, scenario));

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Contains(ArchWorkspaceQueryTests.SectionLines(run.Output, "Rules"), line => line.StartsWith("- Core -> ", StringComparison.Ordinal));
        Assert.Equal(name is not "rules", ArchWorkspaceQueryTests.SectionLines(run.Output, "Debt").Contains(ArchWorkspaceQueryTests.DebtEdge, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("pack")]
    [InlineData("pack-diff")]
    [InlineData("rules")]
    [InlineData("similar")]
    [InlineData("refs")]
    public async Task Workspace_PrintsTheSameBytesTwiceAsync(string name)
    {
        using WorkspaceScenario scenario = await ArchWorkspaceQueryTests.CreateAsync();

        CommandRun first = await WorkspaceRunner.RunInAsync(scenario.Workspace, Token, ArchWorkspaceQueryTests.Arguments(name, scenario));
        CommandRun second = await WorkspaceRunner.RunInAsync(scenario.Workspace, Token, ArchWorkspaceQueryTests.Arguments(name, scenario));

        Assert.True(first.ExitCode is 0 && second.ExitCode is 0, first.Describe() + second.Describe());
        Assert.Equal(first.Output, second.Output);
    }

    [Fact]
    public async Task PackDiff_WithAWorkspaceTakesTheChangeSetFromTheProfileRepositoryNotTheCurrentDirectoryAsync()
    {
        using WorkspaceScenario scenario = await ArchWorkspaceQueryTests.CreateAsync();
        using TempDirectory elsewhere = new();

        CommandRun fromWorkspace = await WorkspaceRunner.RunInAsync(scenario.Workspace, Token, ArchWorkspaceQueryTests.Arguments("pack-diff", scenario));
        CommandRun fromElsewhere = await WorkspaceRunner.RunInAsync(elsewhere.Path, Token, ArchWorkspaceQueryTests.Arguments("pack-diff", scenario));

        Assert.True(fromWorkspace.ExitCode is 0, fromWorkspace.Describe());
        Assert.True(fromElsewhere.ExitCode is 0, fromElsewhere.Describe());
        Assert.Equal(fromWorkspace.Output, fromElsewhere.Output);
        // The change is in Code.cs of the profile repository: its namespace is touched, so its rules and debt edge are listed.
        Assert.Contains(ArchWorkspaceQueryTests.SectionLines(fromWorkspace.Output, "Rules"), line => line.StartsWith("- Core -> ", StringComparison.Ordinal));
        Assert.Contains(ArchWorkspaceQueryTests.DebtEdge, ArchWorkspaceQueryTests.SectionLines(fromWorkspace.Output, "Debt"), StringComparer.Ordinal);
    }
}
