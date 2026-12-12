using System.Globalization;
using System.Text.RegularExpressions;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Tests;

/// <summary>
/// <see cref="TestChangeAnalyzer.DiffAsync"/> on a real git repository with renamed files (#730): the changed lines follow <c>git diff -M</c>, so a moved
/// file counts by its edited head lines under its new path. Each fixture first asserts how git sees the change.
/// </summary>
[Collection(OwnershipSeamGroup.Name)]
public sealed class TestChangeAnalyzerRenameTests : IDisposable
{
    private const string Project = "<Project Sdk=\"Microsoft.NET.Sdk\" />\n";

    public TestChangeAnalyzerRenameTests()
    {
        // The rows run the host's real git, which the ownership check of git judges (#1042): inside the test sandbox a
        // root-owned path reads as the nobody user and the host's git would be refused.
        OwnershipReadSeam.SetRootOwned();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => OwnershipReadSeam.Reset();

    // A test class of the given facts: each method has five body lines of its own, so a one-line edit or a removed method keeps the file
    // well above git's 50% rename similarity.
    private static string TestFile(params string[] names)
    {
        IEnumerable<string> methods = names.Select(static name => $"    [Fact]\n    public void {name}()\n    {{\n{Body(name)}    }}\n");
        return "class C\n{\n" + string.Join('\n', methods) + "}\n";
    }

    private static string Body(string name)
        => string.Concat(Enumerable.Range(1, 5).Select(i => string.Create(CultureInfo.InvariantCulture, $"        Step(\"{name}\", {i});\n")));

    // A production file of twenty statements, one per line.
    private static string Production()
    {
        string statements = string.Concat(Enumerable.Range(1, 20).Select(static i => string.Create(CultureInfo.InvariantCulture, $"        Step({i});\n")));
        return "class Lib\n{\n    public void Run()\n    {\n" + statements + "    }\n}\n";
    }

    private static string Edited(string original, string from, string to)
    {
        string edited = original.Replace(from, to, StringComparison.Ordinal);
        Assert.NotEqual(original, edited, StringComparer.Ordinal);
        return edited;
    }

    private static async Task GitAsync(TempDirectory directory, params string[] arguments)
        => _ = await GitChanges.RunGitAsync(directory.Path, arguments, hint: string.Empty, tempIndex: null, Token);

    private static async Task CommitAsync(TempDirectory directory, string message)
    {
        await GitAsync(directory, "add", "-A");
        await GitAsync(directory, "-c", "user.name=fixture", "-c", "user.email=fixture@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", message);
    }

    // The base commit on main holding the files, then a branch `change` for the edits.
    private static async Task BaseAsync(TempDirectory directory, params (string Path, string Content)[] files)
    {
        foreach ((string path, string content) in files)
        {
            _ = directory.WriteFile(path, content);
        }

        await GitAsync(directory, "init", "-q", "-b", "main");
        await CommitAsync(directory, "base");
        await GitAsync(directory, "checkout", "-q", "-b", "change");
    }

    // `git mv` of each pair, then the contents over the new paths, committed. Git must pair every move as a rename.
    private static async Task MoveAsync(TempDirectory directory, (string From, string To)[] moves, params (string Path, string Content)[] rewritten)
    {
        foreach ((string from, string to) in moves)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(directory.Combine(to))!);
            await GitAsync(directory, "mv", from, to);
        }

        foreach ((string path, string content) in rewritten)
        {
            _ = directory.WriteFile(path, content);
        }

        await CommitAsync(directory, "change");
        string status = await GitChanges.RunGitAsync(directory.Path, ["diff", "-M", "--name-status", "main"], hint: string.Empty, tempIndex: null, Token);
        foreach ((string from, string to) in moves)
        {
            Assert.Matches($@"(?m)^R\d+\t{Regex.Escape(from)}\t{Regex.Escape(to)}$", status);
        }
    }

    // A plain `mv` of each pair, neither staged nor committed, then the contents over the new paths: the new paths are untracked, so git
    // pairs nothing until the diff gets a temp index (#731). The guard checks that the base state has no staged entry for the new path.
    private static async Task PlainMoveAsync(TempDirectory directory, (string From, string To) move, params (string Path, string Content)[] rewritten)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(directory.Combine(move.To))!);
        File.Move(directory.Combine(move.From), directory.Combine(move.To));
        foreach ((string path, string content) in rewritten)
        {
            _ = directory.WriteFile(path, content);
        }

        string status = await GitChanges.RunGitAsync(directory.Path, ["status", "--porcelain", "--untracked-files=all"], hint: string.Empty, tempIndex: null, Token);
        Assert.Contains("?? " + move.To, status, StringComparison.Ordinal);
        Assert.Matches($"(?m)^ D {Regex.Escape(move.From)}$", status);
    }

    private static async Task<TestChangeAnalysis> DiffAsync(TempDirectory directory)
    {
        ChangeSet changeSet = await GitChanges.GetAsync(directory.Path, "main", Token);
        return await TestChangeAnalyzer.DiffAsync(directory.Path, changeSet, Token);
    }

    private static void AssertOnlyMethodBTouched(TestChangeAnalysis analysis)
    {
        Assert.Equal("C.B", Assert.Single(analysis.TouchedTestKeys));
        Assert.Empty(analysis.DeletedTests);
        Assert.False(analysis.ChangedLines.Files["P/Sub/New.cs"].WholeFile);
    }

    private static ChangedLinesCoverageResult AssertOnlyTheEditedLineIsAsked(TestChangeAnalysis analysis)
    {
        ChangedFileLines moved = analysis.ChangedLines.Files["src/Lib/Sub/New.cs"];
        Assert.False(moved.WholeFile);
        Assert.Equal(new ChangedLineRange(11, 11), Assert.Single(moved.Ranges));

        // Every line of the moved file is an executable line none of the tests ran: only the edited one is asked for.
        Dictionary<string, Dictionary<int, int>> hits = new(StringComparer.Ordinal)
        {
            ["src/Lib/Sub/New.cs"] = Enumerable.Range(1, 26).ToDictionary(static line => line, static _ => 0),
        };
        string[] projects = ["src/Lib"];
        ChangedLinesCoverageResult result = ChangedLinesCoverage.Evaluate(new FileCoverage(hits), analysis.ChangedLines, projects, projects, []);

        Assert.Equal(1, result.Total);
        Assert.Equal([11], result.UncoveredLinesByFile["src/Lib/Sub/New.cs"]);
        return result;
    }

    [Fact]
    public async Task Diff_AMovedTestFileWithOneEditedMethod_TouchesOnlyThatMethodAsync()
    {
        using TempDirectory directory = new();
        await BaseAsync(directory, ("P/P.csproj", Project), ("P/Old.cs", TestFile("A", "B", "C")));
        await MoveAsync(directory, [("P/Old.cs", "P/Sub/New.cs")], ("P/Sub/New.cs", Edited(TestFile("A", "B", "C"), "Step(\"B\", 3);", "Step(\"B\", 33);")));

        TestChangeAnalysis analysis = await DiffAsync(directory);

        AssertOnlyMethodBTouched(analysis);
    }

    [Fact]
    public async Task Diff_ATestDeletedInsideARenamedFile_IsReportedAsDeletedAsync()
    {
        using TempDirectory directory = new();
        await BaseAsync(directory, ("P/P.csproj", Project), ("P/Old.cs", TestFile("A", "B", "C", "D")));
        await MoveAsync(directory, [("P/Old.cs", "P/New.cs")], ("P/New.cs", TestFile("A", "C", "D")));

        TestChangeAnalysis analysis = await DiffAsync(directory);

        Assert.Equal(new DeletedTest("C.B", "P/Old.cs", 13, DeletedTestReason.Removed), Assert.Single(analysis.DeletedTests));
        Assert.Empty(analysis.TouchedTestKeys);
    }

    [Fact]
    public async Task Diff_AMovedProductionFileWithOneEditedLine_AsksCoverageOnlyForThatLineAsync()
    {
        using TempDirectory directory = new();
        await BaseAsync(directory, ("src/Lib/Lib.csproj", Project), ("src/Lib/Old.cs", Production()));
        await MoveAsync(directory, [("src/Lib/Old.cs", "src/Lib/Sub/New.cs")], ("src/Lib/Sub/New.cs", Edited(Production(), "Step(7);", "Step(77);")));

        TestChangeAnalysis analysis = await DiffAsync(directory);

        ChangedLinesCoverageResult result = AssertOnlyTheEditedLineIsAsked(analysis);
        Assert.Empty(result.NotMeasuredPaths);
    }

    [Fact]
    public async Task Diff_APlainMovedTestFileWithOneEditedMethod_TouchesOnlyThatMethodAsync()
    {
        using TempDirectory directory = new();
        await BaseAsync(directory, ("P/P.csproj", Project), ("P/Old.cs", TestFile("A", "B", "C")));
        await PlainMoveAsync(directory, ("P/Old.cs", "P/Sub/New.cs"), ("P/Sub/New.cs", Edited(TestFile("A", "B", "C"), "Step(\"B\", 3);", "Step(\"B\", 33);")));

        TestChangeAnalysis analysis = await DiffAsync(directory);

        AssertOnlyMethodBTouched(analysis);
        Assert.False(analysis.ChangedLines.IsChanged("P/Old.cs"));
    }

    [Fact]
    public async Task Diff_APlainMovedProductionFileWithOneEditedLine_AsksCoverageOnlyForThatLineAsync()
    {
        using TempDirectory directory = new();
        await BaseAsync(directory, ("src/Lib/Lib.csproj", Project), ("src/Lib/Old.cs", Production()));
        await PlainMoveAsync(directory, ("src/Lib/Old.cs", "src/Lib/Sub/New.cs"), ("src/Lib/Sub/New.cs", Edited(Production(), "Step(7);", "Step(77);")));

        TestChangeAnalysis analysis = await DiffAsync(directory);

        _ = AssertOnlyTheEditedLineIsAsked(analysis);
    }

    // Pinned by #730 as SYT-DELETED, flipped by #752 (R-073): the head file that git -M pairs with a base test file stands in for its tests,
    // so a whole test project directory that moved with its csproj keeps its tests.
    [Fact]
    public async Task Diff_AWholeTestProjectDirectoryMove_KeepsItsTestsViaThePairedHeadFile_See752Async()
    {
        using TempDirectory directory = new();
        await BaseAsync(directory, ("src/X.Tests/X.Tests.csproj", Project), ("src/X.Tests/T.cs", TestFile("A", "B")));
        await MoveAsync(directory, [("src/X.Tests/X.Tests.csproj", "tests/X.Tests/X.Tests.csproj"), ("src/X.Tests/T.cs", "tests/X.Tests/T.cs")]);

        TestChangeAnalysis analysis = await DiffAsync(directory);

        Assert.Empty(analysis.DeletedTests);
    }

    // The pairing is narrower than the new project: a test removed from the moved file still reads as deleted.
    [Fact]
    public async Task Diff_AMovedProjectWhoseFileLostATest_ReportsOnlyTheLostTestAsync()
    {
        using TempDirectory directory = new();
        await BaseAsync(directory, ("src/X.Tests/X.Tests.csproj", Project), ("src/X.Tests/T.cs", TestFile("A", "B", "C")));
        await MoveAsync(
            directory,
            [("src/X.Tests/X.Tests.csproj", "tests/X.Tests/X.Tests.csproj"), ("src/X.Tests/T.cs", "tests/X.Tests/T.cs")],
            ("tests/X.Tests/T.cs", TestFile("A", "B")));

        TestChangeAnalysis analysis = await DiffAsync(directory);

        DeletedTest lost = Assert.Single(analysis.DeletedTests);
        Assert.Equal("C.C", lost.Key);
    }

    // The decoy: a test file is deleted and an unrelated new file with the same method names appears in another project. Git does not pair
    // them, so the new file cannot hide the deletion.
    [Fact]
    public async Task Diff_ADeletedTestFileWithAnUnrelatedNewFileElsewhere_StaysDeleted_See752Async()
    {
        using TempDirectory directory = new();
        await BaseAsync(
            directory,
            ("src/X.Tests/X.Tests.csproj", Project),
            ("src/X.Tests/T.cs", TestFile("A", "B")),
            ("src/Y.Tests/Y.Tests.csproj", Project));
        await GitAsync(directory, "rm", "-q", "src/X.Tests/T.cs");
        _ = directory.WriteFile("src/Y.Tests/Other.cs", "class C\n{\n    [Fact]\n    public void A() { }\n\n    [Fact]\n    public void B() { }\n}\n");
        await CommitAsync(directory, "change");
        Assert.DoesNotMatch(@"(?m)^R\d+\t", await GitChanges.RunGitAsync(directory.Path, ["diff", "-M", "--name-status", "main"], hint: string.Empty, tempIndex: null, Token));

        TestChangeAnalysis analysis = await DiffAsync(directory);

        Assert.Equal<string>(["C.A", "C.B"], [.. analysis.DeletedTests.Select(static d => d.Key).Order(StringComparer.Ordinal)], StringComparer.Ordinal);
        Assert.All(analysis.DeletedTests, static d => Assert.Equal("src/X.Tests/T.cs", d.Path));
    }
}
