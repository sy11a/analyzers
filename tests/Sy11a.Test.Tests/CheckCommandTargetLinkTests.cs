using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

/// <summary>
/// <c>sy11a-test check</c> with a target named through a folder link inside the repository (#881): exit 2 and a message on stderr that names
/// the link and the spelled target. The refusal comes before the affected context, a build or any report is made.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class CheckCommandTargetLinkTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // A repository root (a .git directory), a real folder `real/sub` and a link `link` to `real`, all inside it.
    private string PlantLink() => TargetLinkRepository.PlantFolderLink(_temp.Combine("repo"));

    private static async Task<(int ExitCode, string Error)> RunAsync(params string[] args)
    {
        TextWriter original = Console.Error;
        await using StringWriter captured = new();
        Console.SetError(captured);
        try
        {
            int exitCode = await CliRoot.Build().Parse(args).InvokeAsync(configuration: null, TestContext.Current.CancellationToken);
            return (exitCode, captured.ToString());
        }
        finally
        {
            Console.SetError(original);
        }
    }

    [Fact]
    public async Task Check_WithADirectoryTargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        string link = PlantLink();
        string spelled = Path.Combine(link, "sub");

        (int exitCode, string error) = await RunAsync("check", "--full", spelled);

        Assert.Equal(2, exitCode);
        TargetLinkRepository.AssertRefusalNames("sy11a-test", error, link, spelled);
    }

    [Fact]
    public async Task Check_WithAFileTargetThroughAFolderLink_ExitsTwoNamingTheLinkAsync()
    {
        string link = PlantLink();
        _ = _temp.WriteFile(Path.Combine("repo", "real", "App.slnx"), "<Solution />");
        string spelled = Path.Combine(link, "App.slnx");

        (int exitCode, string error) = await RunAsync("check", "--full", spelled);

        Assert.Equal(2, exitCode);
        TargetLinkRepository.AssertRefusalNames("sy11a-test", error, link, spelled);
    }
}
