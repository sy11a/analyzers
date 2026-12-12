using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The refusal of a target named through a folder link inside the repository (#881), run in this process with the console captured:
/// <c>check</c>, <c>debt</c> and <c>init</c> answer exit 2 before anything is loaded, so MSBuild is not needed.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class RepositoryTargetLinkConsoleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A repository root (a .git directory), a real folder `real` holding App.slnx and a link `link` to `real`, all inside it.
    private static (string Link, string RealSolution, string LinkedSolution) PlantLink(TempDirectory directory)
    {
        string link = TargetLinkRepository.PlantFolderLink(directory.Path);
        string real = directory.WriteFile(Path.Combine("real", "App.slnx"), "<Solution />");
        return (link, real, Path.Combine(link, "App.slnx"));
    }

    [Fact]
    public async Task Check_WithATargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        using TempDirectory directory = new();
        (string link, _, string spelled) = PlantLink(directory);
        using ConsoleCapture console = new();

        int exitCode = await CheckCommand.RunAsync(spelled, output: null, affected: false, baseRefOverride: null, Token);

        Assert.Equal(2, exitCode);
        TargetLinkRepository.AssertRefusalNames("sy11a-arch", console.Error, link);
    }

    [Fact]
    public async Task Init_WithATargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        using TempDirectory directory = new();
        (string link, _, string spelled) = PlantLink(directory);
        using ConsoleCapture console = new();

        int exitCode = await InitCommand.RunAsync(spelled, workspace: null, Token);

        Assert.Equal(2, exitCode);
        TargetLinkRepository.AssertRefusalNames("sy11a-arch", console.Error, link);
    }

    [Fact]
    public async Task ResolveTarget_ThroughAFolderLink_PrintsTheRefusalAndReturnsNullAsync()
    {
        using TempDirectory directory = new();
        (string link, _, string spelled) = PlantLink(directory);
        using ConsoleCapture console = new();

        ArchLoadedContext? context = await ArchCommandTarget.ResolveAsync(spelled, workspace: null, gatherUses: false, Token);

        Assert.Null(context);
        TargetLinkRepository.AssertRefusalNames("sy11a-arch", console.Error, link);
    }

    [Fact]
    public async Task Debt_WithTheFirstTargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        using TempDirectory directory = new();
        (string link, _, string spelled) = PlantLink(directory);
        using ConsoleCapture console = new();

        int exitCode = await DebtCommand.RunAsync([spelled], addNew: false, Token);

        Assert.Equal(2, exitCode);
        TargetLinkRepository.AssertRefusalNames("sy11a-arch", console.Error, link);
    }
}
