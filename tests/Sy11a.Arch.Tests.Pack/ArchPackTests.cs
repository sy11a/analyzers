using System.Text.RegularExpressions;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>sy11a-arch pack</c> and <c>rules</c> through the tool (0005 R-001, R-002, R-005, S-1): Markdown on stdout, no file, the same text twice.
/// </summary>
public sealed partial class ArchPackTests
{
    private const string ExpectedBody =
        "## Rules\n"
        + "- Domain -> [L:Legacy] [migration] debt\n"
        + "- Domain -> [L:Shared] [layering]\n"
        + "- diagram: Domain -.-> Legacy\n"
        + "- diagram: Domain -> Shared\n"
        + "## Debt\n"
        + "- Domain -> [L:Legacy] [migration] debt\n"
        + "- M:App.Domain.Orders.Order.Validate(System.Int32) (App): cc=31\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"^- project App: Ca 0, Ce \d+, I (\d\.\d\d|-), D (\d\.\d\d|-)\n$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProjectLine { get; }

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}|\d{1,2}:\d{2}:\d{2}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TimestampLike { get; }

    [Fact]
    public async Task Pack_OfAFilePrintsTheRulesTheDiagramAndTheDebtOfItsLayerAsync()
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Code.cs", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] lines = run.Output.ReplaceLineEndings("\n").Split('\n', 2);
        Assert.StartsWith("<!-- sy11a-arch pack ", lines[0], StringComparison.Ordinal);
        Assert.Contains(" | budget 2000 tokens | ", lines[0], StringComparison.Ordinal);
        Assert.EndsWith(" | semantic: not built -->", lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain(" | diff ", lines[0], StringComparison.Ordinal);
        // Sections 4 to 6 are new in P2: no watched metric, no git in the fixture (the section 5 item), the project line of App, no LCOM4 type.
        Assert.StartsWith(ExpectedBody + "## Change coupling\n- change coupling: git unavailable\n## Structure\n", lines[1], StringComparison.Ordinal);
        Assert.Matches(ProjectLine, lines[1][(ExpectedBody.Length + "## Change coupling\n- change coupling: git unavailable\n## Structure\n".Length)..]);
    }

    [Fact]
    public async Task Pack_PrintsTheSameBytesTwiceAsync()
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);

        CommandRun first = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Code.cs", "--target", solution);
        CommandRun second = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Code.cs", "--target", solution);

        Assert.True(first.ExitCode is 0 && second.ExitCode is 0, first.Describe() + second.Describe());
        Assert.Equal(first.Output, second.Output);
    }

    [Fact]
    public async Task Pack_HasNoAbsolutePathNoTimestampAndWritesNoFileAsync()
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);
        IReadOnlyList<string> before = ReportFixtures.Listing(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Code.cs", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.DoesNotContain(directory.Path, run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("/tmp", run.Output, StringComparison.Ordinal);
        Assert.False(TimestampLike.IsMatch(run.Output), run.Output);
        Assert.Equal(before, ReportFixtures.Listing(directory));
    }

    [Fact]
    public async Task Pack_OfANamespaceWithNoFileYetGivesTheRulesOfItsLayerAsync()
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App.Domain.Handlers", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        string body = run.Output.ReplaceLineEndings("\n").Split('\n', 2)[1];
        Assert.StartsWith("## Rules\n- Domain -> [L:Legacy] [migration] debt\n- Domain -> [L:Shared] [layering]\n", body, StringComparison.Ordinal);
        Assert.Contains("## Debt\n- Domain -> [L:Legacy] [migration] debt\n", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rules_OfANamespaceIsSectionOneOnlyWithNoBudgetAsync()
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "rules", "App.Domain.Handlers", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] lines = run.Output.ReplaceLineEndings("\n").Split('\n', 2);
        Assert.Contains(" | budget none | ", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("## Rules\n- Domain -> [L:Legacy] [migration] debt\n- Domain -> [L:Shared] [layering]\n", lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain("## Debt", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("## Cut", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_AnArgumentThatIsNeitherAFileNorANamespaceIsExitTwoWithTheHintAsync()
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "Missing/File.cs", "--target", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-arch: not a file or namespace: Missing/File.cs", run.Error, StringComparison.Ordinal);
        Assert.Contains("hint: give an existing .cs path of the solution, or the target namespace of a new file", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Pack_ABlankArgumentIsExitTwoWithTheHintAsync(string argument)
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", argument, "--target", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-arch: not a file or namespace:", run.Error, StringComparison.Ordinal);
        Assert.Contains("hint: give an existing .cs path of the solution, or the target namespace of a new file", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    [Fact]
    public async Task Pack_AnExistingFileOutsideTheSolutionIsExitTwoAsync()
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "Other/Stray.cs", "--target", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-arch: not a document of the solution: Other/Stray.cs", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    [Fact]
    public async Task Pack_WithoutAnArgumentIsAUsageErrorAsync()
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "--target", solution);

        // The pack command's validator rejects it at parse time (exit 1, as for every other command's usage error), before PackCommand.RunAsync runs.
        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Contains("Required argument missing for command: 'pack'", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("## ", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_AMissingManifestIsExitTwoAsync()
    {
        using TempDirectory directory = new();
        string solution = PackFixture.Create(directory);
        File.Delete(directory.Combine("architecture.yaml"));

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Code.cs", "--target", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-MANIFEST", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }
}
