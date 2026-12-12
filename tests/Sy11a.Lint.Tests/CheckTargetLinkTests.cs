using Sy11a.Gate.Tests;

namespace Sy11a.Lint.Tests;

/// <summary>
/// <c>sy11a-lint check</c> with a target named through a folder link inside the repository (#881): exit 2 and a message on stderr that names
/// the link and the spelled target. The refusal comes before the tool-target check, a build or any report is made.
/// </summary>
public sealed class CheckTargetLinkTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-lint-targetlink-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // A repository root (a .git directory), a real folder `real/sub` and a link `link` to `real`, all inside it.
    private string PlantLink() => TargetLinkRepository.PlantFolderLink(_root);

    [Fact]
    public async Task Check_WithADirectoryTargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        string link = PlantLink();
        string spelled = Path.Combine(link, "sub");

        ToolRun run = await ToolHarness.RunAsync(["check", spelled]);

        run.AssertExit(2);
        TargetLinkRepository.AssertRefusalNames("sy11a-lint", run.Stderr, link, spelled);
    }

    [Fact]
    public async Task Check_WithAFileTargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        string link = PlantLink();
        await File.WriteAllTextAsync(Path.Combine(_root, "real", "App.slnx"), "<Solution />", TestContext.Current.CancellationToken);
        string spelled = Path.Combine(link, "App.slnx");

        ToolRun run = await ToolHarness.RunAsync(["check", spelled]);

        run.AssertExit(2);
        TargetLinkRepository.AssertRefusalNames("sy11a-lint", run.Stderr, link, spelled);
    }
}
