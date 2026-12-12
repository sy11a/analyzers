namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>sy11a-arch check</c> with a target named through a folder link inside the repository (#881): a tool error (exit 2), because the link
/// would move the repository boundary out of the checkout. The refusal comes before anything is loaded or built.
/// </summary>
public sealed class ArchTargetLinkTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A repository root (a .git directory), a real folder `real/sub` and a link `link` to `real`, all inside it.
    private static (string Link, string Spelled) PlantLink(TempDirectory directory)
    {
        string link = TargetLinkRepository.PlantFolderLink(directory.Path);
        return (link, Path.Combine(link, "sub"));
    }

    [Fact]
    public async Task Check_WithADirectoryTargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        using TempDirectory directory = new();
        (string link, string spelled) = PlantLink(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", spelled);

        Assert.True(run.ExitCode is 2, run.Describe());
        TargetLinkRepository.AssertRefusalNames("sy11a-arch", run.Error, link, spelled);
    }

    [Fact]
    public async Task Check_WithAFileTargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        using TempDirectory directory = new();
        (string link, _) = PlantLink(directory);
        string file = directory.WriteFile(Path.Combine("real", "App.slnx"), "<Solution />");
        string spelled = Path.Combine(link, Path.GetFileName(file));

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", spelled);

        Assert.True(run.ExitCode is 2, run.Describe());
        TargetLinkRepository.AssertRefusalNames("sy11a-arch", run.Error, link, spelled);
    }

    // A valid single-project solution in a directory of its own, which is a repository root (a .git directory).
    private static string Repository(TempDirectory directory)
    {
        _ = Directory.CreateDirectory(directory.Combine(".git"));
        return FixtureSolutions.Layered(directory);
    }

    [Fact]
    public async Task Debt_WithATargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        using TempDirectory directory = new();
        (string link, _) = PlantLink(directory);
        _ = directory.WriteFile(Path.Combine("real", "App.slnx"), "<Solution />");
        string spelled = Path.Combine(link, "App.slnx");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "debt", spelled);

        Assert.True(run.ExitCode is 2, run.Describe());
        TargetLinkRepository.AssertRefusalNames("sy11a-arch", run.Error, link);
    }

    [Fact]
    public async Task Debt_WithTwoTargetsOfDifferentRepositoryRoots_ExitsTwoAsync()
    {
        using TempDirectory first = new();
        using TempDirectory second = new();
        string firstSolution = Repository(first);
        string secondSolution = Repository(second);

        CommandRun run = await ArchTool.RunAsync(first.Path, Token, "debt", firstSolution, secondSolution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-arch:", run.Error, StringComparison.Ordinal);
    }
}
