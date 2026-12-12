using Sy11a.Arch.Cli;
using Sy11a.Gate.ProcessTests;
using Sy11a.Gate.Tests;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The two <c>debt</c> refusals that need the repository-root probe to answer (#881, #1219 item 5): the probe fails closed, so
/// a run with no git reaches its own refusal first and never the two-roots or folder-link check these rows assert. They moved
/// here from the small tier, which runs without git, and plant real <c>git init</c> repositories.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class RepositoryTargetLinkGitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<string> RealRepositoryAsync(TempDirectory directory)
    {
        _ = await HostileRepository.SetUpAsync(directory.Path, Token, "init", "--quiet");
        return directory.WriteFile("App.slnx", "<Solution />");
    }

    [Fact]
    public async Task Debt_WithALaterTargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        using TempDirectory directory = new();
        _ = await HostileRepository.SetUpAsync(directory.Path, Token, "init", "--quiet");
        string link = TargetLinkRepository.PlantFolderLink(directory.Path);
        string real = directory.WriteFile(Path.Combine("real", "App.slnx"), "<Solution />");
        string spelled = Path.Combine(link, "App.slnx");
        using ConsoleCapture console = new();

        int exitCode = await DebtCommand.RunAsync([real, spelled], addNew: false, Token);

        Assert.Equal(2, exitCode);
        TargetLinkRepository.AssertRefusalNames("sy11a-arch", console.Error, link);
    }

    [Fact]
    public async Task Debt_WithTargetsOfTwoRepositoryRoots_ExitsTwoNamingBothRootsAsync()
    {
        using TempDirectory first = new();
        using TempDirectory second = new();
        string firstSolution = await RealRepositoryAsync(first);
        string secondSolution = await RealRepositoryAsync(second);
        using ConsoleCapture console = new();

        int exitCode = await DebtCommand.RunAsync([firstSolution, secondSolution], addNew: false, Token);

        Assert.Equal(2, exitCode);
        Assert.Contains("span two repository roots", console.Error, StringComparison.Ordinal);
        Assert.Contains(first.Path, console.Error, StringComparison.Ordinal);
        Assert.Contains(second.Path, console.Error, StringComparison.Ordinal);
    }
}
