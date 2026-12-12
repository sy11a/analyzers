namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>sy11a-arch similar</c> and <c>refs</c> through the tool on an MSBuild-loaded solution (0005 R-005): the argument forms, the exits, the same text for a file and for its type.
/// <c>Circle</c> and <c>Square</c> implement <c>IShape</c> with the same members, and <c>Amb.Go</c> has two overloads.
/// </summary>
public sealed class SimilarRefsCliTests
{
    private const string Reuse = "## Reuse\n- Circle ~ Square (App/Square.cs): 1.000\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Create(TempDirectory directory)
    {
        string solution = ReportFixtures.SingleProject(directory, ReportFixtures.Clean, Shape("Circle", "c"));
        _ = directory.WriteFile("App/Square.cs", Shape("Square", "s"));
        _ = directory.WriteFile("App/IShape.cs", "namespace Shapes\n{\n    public interface IShape { double Area(); double Perimeter(); string Name(); }\n}\n");
        _ = directory.WriteFile("App/Amb.cs", "namespace Shapes\n{\n    public class Amb { public void Go() { } public void Go(int count) { } }\n}\n");
        return solution;
    }

    private static string Shape(string name, string label)
        => "namespace Shapes\n{\n    public class " + name + " : IShape { public double Area() { return 1; } public double Perimeter() { return 2; } public string Name() { return \"" + label + "\"; } }\n}\n";

    private static string Body(CommandRun run)
    {
        Assert.True(run.ExitCode is 0, run.Describe());
        string[] lines = run.Output.ReplaceLineEndings("\n").Split('\n', 2);
        Assert.StartsWith("<!-- sy11a-arch pack ", lines[0], StringComparison.Ordinal);
        Assert.Contains(" | budget none | ", lines[0], StringComparison.Ordinal);
        return lines[1];
    }

    [Theory]
    [InlineData("App/Code.cs")]
    [InlineData("T:Shapes.Circle")]
    [InlineData("Shapes.Circle")]
    [InlineData("Shapes.Circle.Area")]
    [InlineData("M:Shapes.Circle.Area")]
    public async Task Similar_AFileAndItsTypeAndItsMemberGiveTheSameReuseSectionAsync(string argument)
    {
        using TempDirectory directory = new();
        string solution = Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "similar", argument, "--target", solution);

        Assert.Equal(Reuse, Body(run));
    }

    [Fact]
    public async Task Similar_PrintsTheSameBytesTwiceAsync()
    {
        using TempDirectory directory = new();
        string solution = Create(directory);

        CommandRun first = await ArchTool.RunAsync(directory.Path, Token, "similar", "App/Code.cs", "--target", solution);
        CommandRun second = await ArchTool.RunAsync(directory.Path, Token, "similar", "App/Code.cs", "--target", solution);

        Assert.True(first.ExitCode is 0 && second.ExitCode is 0, first.Describe() + second.Describe());
        Assert.Equal(first.Output, second.Output);
    }

    [Fact]
    public async Task Refs_ListsTheUsesOfAnInterfaceByIdAndByNameAsync()
    {
        using TempDirectory directory = new();
        string solution = Create(directory);

        CommandRun byId = await ArchTool.RunAsync(directory.Path, Token, "refs", "T:Shapes.IShape", "--target", solution);
        CommandRun byName = await ArchTool.RunAsync(directory.Path, Token, "refs", "Shapes.IShape", "--target", solution);

        const string expected = "## References\n- App/Code.cs:3 T:Shapes.Circle\n- App/Square.cs:3 T:Shapes.Square\n";
        Assert.Equal(expected, Body(byId));
        Assert.Equal(expected, Body(byName));
    }

    [Fact]
    public async Task Refs_WithNoReferenceSaysSoAsync()
    {
        using TempDirectory directory = new();
        string solution = Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "refs", "Shapes.Amb", "--target", solution);

        Assert.Equal("## References\n- no references\n", Body(run));
    }

    [Theory]
    [InlineData("similar")]
    [InlineData("refs")]
    public async Task Query_AnUnknownSymbolIsExitOneAsync(string command)
    {
        using TempDirectory directory = new();
        string solution = Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, command, "Shapes.Nope", "--target", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal("sy11a-arch: unknown symbol Shapes.Nope\n", run.Error.ReplaceLineEndings("\n"));
        Assert.Empty(run.Output);
    }

    [Theory]
    [InlineData("similar")]
    [InlineData("refs")]
    public async Task Query_AnAmbiguousSymbolIsExitOneWithTheSortedIdsAsync(string command)
    {
        using TempDirectory directory = new();
        string solution = Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, command, "Shapes.Amb.Go", "--target", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal(
            "sy11a-arch: ambiguous symbol Shapes.Amb.Go\nM:Shapes.Amb.Go\nM:Shapes.Amb.Go(System.Int32)\n",
            run.Error.ReplaceLineEndings("\n"));
        Assert.Empty(run.Output);
    }

    [Theory]
    [InlineData("similar")]
    [InlineData("refs")]
    public async Task Query_AnEmptyArgumentIsExitTwoWithAHintAsync(string command)
    {
        using TempDirectory directory = new();
        string solution = Create(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, command, string.Empty, "--target", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("hint:", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }
}
