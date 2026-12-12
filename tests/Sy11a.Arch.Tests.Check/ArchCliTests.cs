using System.Text.Json;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The CLI against real MSBuild: the tool runs as a child process on small solutions in temp directories.
/// </summary>
public sealed class ArchCliTests
{
    [Fact]
    public async Task Check_FullWritesTheSarifReportAndTheMarkdownAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.LayeredWithManifest(directory);
        string sarif = directory.Combine("artifacts", "sy11a-arch", "check.sarif");

        CommandRun run = await ArchTool.RunAsync(directory.Path, TestContext.Current.CancellationToken, "check", "--full", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Contains("sy11a-arch: clean", run.Output, StringComparison.Ordinal);
        Assert.Contains($"sarif: {sarif}", run.Output, StringComparison.Ordinal);
        using JsonDocument report = JsonDocument.Parse(await File.ReadAllTextAsync(sarif, TestContext.Current.CancellationToken));
        Assert.Equal("2.1.0", report.RootElement.GetProperty("version").GetString());
        JsonElement driver = report.RootElement.GetProperty("runs")[0].GetProperty("tool").GetProperty("driver");
        Assert.Equal("sy11a-arch", driver.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Check_FullWritesTheReportWhereOutputSaysAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.LayeredWithManifest(directory);
        string sarif = directory.Combine("reports", "arch.sarif");

        CommandRun run = await ArchTool.RunAsync(directory.Path, TestContext.Current.CancellationToken, "check", "--full", "--output", "reports/arch.sarif", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.True(File.Exists(sarif), run.Describe());
        Assert.False(File.Exists(directory.Combine("artifacts", "sy11a-arch", "check.sarif")), run.Describe());
    }

    // #1320: a Visual Basic, an F# or an unknown project type next to the C# project fails closed in the load, not in the restore.
    [Theory]
    [MemberData(nameof(FixtureSolutions.UnloadableProjectKinds), MemberType = typeof(FixtureSolutions))]
    public async Task Check_AFailedLoadIsReportedAsAToolProblemWithExitCodeTwoAsync(string kind)
    {
        using TempDirectory directory = new();

        CommandRun run = await ArchTool.AssertLoadFailsAsync(directory, kind, "could not check", static r => r.Output, "check", "--full");

        Assert.True(File.Exists(directory.Combine("artifacts", "sy11a-arch", "check.sarif")), run.Describe());
    }

    [Theory]
    [InlineData("check", "--full", "--affected")]
    [InlineData("check", "--base", "x")]
    [InlineData("check", "--base", "x", "--full")]
    public async Task Check_ContradictoryArgumentsExitWithCodeTwoAsync(params string[] arguments)
    {
        using TempDirectory directory = new();

        CommandRun run = await ArchTool.RunAsync(directory.Path, TestContext.Current.CancellationToken, arguments);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.NotEmpty(run.Error);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("init")]
    public async Task Commands_ATargetThatDoesNotExistExitsWithCodeTwoAsync(string command)
    {
        using TempDirectory directory = new();

        CommandRun run = await ArchTool.RunAsync(directory.Path, TestContext.Current.CancellationToken, command, directory.Combine("missing.slnx"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("target not found", run.Error, StringComparison.Ordinal);
    }
}
