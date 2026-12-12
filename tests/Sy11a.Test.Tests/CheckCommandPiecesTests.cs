using System.Reflection;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The pieces `CheckCommand.ExecuteSelectedAsync` was split into are private, and the whole method needs a real
// build. Each piece is reachable on its own, in-process, by reflection (the pattern AffectedContextFailureTests
// uses): the shared `ReportContext` record is built by hand and the helpers are invoked directly.
[Collection(ConsoleCollection.Name)]
public sealed class CheckCommandPiecesTests : IDisposable
{
    private const BindingFlags NonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;

    private static readonly Type _contextType = typeof(CheckCommand).GetNestedType("ReportContext", BindingFlags.NonPublic)!;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string SarifPath => _temp.Combine("out", "check.sarif");

    private object NewContext(
        List<Finding> findings,
        List<ToolProblem> problems,
        IReadOnlyList<RunOtherConfiguration>? otherConfigurations = null)
    {
        return Activator.CreateInstance(
            _contextType,
            "affected", null, null, Array.Empty<RunProject>(), findings, problems, SarifPath, _temp.Path, otherConfigurations)!;
    }

    private static object? Invoke(string name, params object?[] arguments)
    {
        MethodInfo method = typeof(CheckCommand).GetMethod(name, NonPublicStatic)!;
        Assert.NotNull(method);
        return method.Invoke(null, arguments);
    }

    private static AffectedRunInputs InputsWithDeletedTests(params DeletedTest[] deleted)
    {
        return new(
            new TestChangeAnalysis(
                deleted,
                new HashSet<string>(StringComparer.Ordinal),
                new ChangedLines(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal), NoRepositoryRoot.Value),
                []),
            [],
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
    }

    private static async Task<int> WithQuietConsoleAsync(Func<int> action)
    {
        TextWriter original = Console.Out;
        await using StringWriter captured = new();
        Console.SetOut(captured);
        try
        {
            return action();
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void CollectDeletedTests_NoAffectedInputs_AddsNothing()
    {
        List<Finding> findings = [];

        _ = Invoke("CollectDeletedTests", null, NewContext(findings, []));

        Assert.Empty(findings);
    }

    [Fact]
    public void CollectDeletedTests_DeletedAndSkippedTests_AddOneNoteEach()
    {
        List<Finding> findings = [];
        AffectedRunInputs inputs = InputsWithDeletedTests(
            new DeletedTest("Lib.Tests.A.Gone", "src/Lib.Tests/A.cs", 12, DeletedTestReason.Removed),
            new DeletedTest("Lib.Tests.A.Off", "src/Lib.Tests/A.cs", 30, DeletedTestReason.Skipped));

        _ = Invoke("CollectDeletedTests", inputs, NewContext(findings, []));

        Assert.Equal(2, findings.Count);
        Assert.All(findings, f =>
        {
            Assert.Equal("SYT-DELETED", f.RuleId);
            Assert.Equal("note", f.Level);
        });
        Assert.Contains("was removed", findings[0].Message, StringComparison.Ordinal);
        Assert.Contains("was disabled with Skip", findings[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteReport_DeletedTestNoteOnly_ExitsZeroAndTheSarifCarriesTheNoteAsync()
    {
        List<Finding> findings = [];
        _ = Invoke(
            "CollectDeletedTests",
            InputsWithDeletedTests(new DeletedTest("Lib.Tests.A.Gone", "src/Lib.Tests/A.cs", 12, DeletedTestReason.Removed)),
            NewContext(findings, []));
        object context = NewContext(findings, []);

        int exitCode = await WithQuietConsoleAsync(() => (int)Invoke("WriteReport", context, 1.5, string.Empty)!);

        Assert.Equal(0, exitCode);
        string sarif = await File.ReadAllTextAsync(SarifPath, TestContext.Current.CancellationToken);
        Assert.Contains("SYT-DELETED", sarif, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteReport_WithAToolProblem_ExitsTwoWithTheProblemInTheSarifAsync()
    {
        object context = NewContext([], [new ToolProblem("SYT-PREFLIGHT", "bubblewrap is missing")]);

        int exitCode = await WithQuietConsoleAsync(() => (int)Invoke("WriteReport", context, null, string.Empty)!);

        Assert.Equal(2, exitCode);
        string sarif = await File.ReadAllTextAsync(SarifPath, TestContext.Current.CancellationToken);
        Assert.Contains("SYT-PREFLIGHT", sarif, StringComparison.Ordinal);
        Assert.Contains("bubblewrap is missing", sarif, StringComparison.Ordinal);
    }

    // The evidence-problem exit of ExecuteSelectedAsync is `WriteReport` over a context that already carries the rows.
    [Fact]
    public async Task WriteReport_WithOtherConfigurations_ListsThemInTheSarifAndExitsTwoOnAnEvidenceProblemAsync()
    {
        IReadOnlyList<RunOtherConfiguration> rows = [new RunOtherConfiguration("Lib", "src/Lib/Lib.csproj", "Release")];
        object context = NewContext([], [new ToolProblem("SY-BUILDLOG", "the record was rejected")], rows);

        int exitCode = await WithQuietConsoleAsync(() => (int)Invoke("WriteReport", context, 2.0, string.Empty)!);

        Assert.Equal(2, exitCode);
        string sarif = await File.ReadAllTextAsync(SarifPath, TestContext.Current.CancellationToken);
        Assert.Contains("sy11a.otherConfigurations", sarif, StringComparison.Ordinal);
        Assert.Contains("src/Lib/Lib.csproj", sarif, StringComparison.Ordinal);
        Assert.Contains("Release", sarif, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportBuildFailure_WritesSyBuildWithTheOutputTailAndKeepsTheDeletedNotesAsync()
    {
        List<Finding> findings = [];
        List<ToolProblem> problems = [];
        _ = Invoke(
            "CollectDeletedTests",
            InputsWithDeletedTests(new DeletedTest("Lib.Tests.A.Gone", "src/Lib.Tests/A.cs", 12, DeletedTestReason.Removed)),
            NewContext(findings, problems));
        BuildSelectionResult outcome = new(
            Seconds: 3.0,
            new BuildResult(1, "error CS1002: ; expected"),
            [],
            CscEvidenceIndex.Empty,
            OtherConfigurations: null);
        object context = NewContext(findings, problems);

        int exitCode = await WithQuietConsoleAsync(() => (int)Invoke("ReportBuildFailure", outcome, context)!);

        Assert.Equal(2, exitCode);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-BUILD", problem.Id);
        Assert.StartsWith("the build failed (exit 1)", problem.Message, StringComparison.Ordinal);
        string sarif = await File.ReadAllTextAsync(SarifPath, TestContext.Current.CancellationToken);
        Assert.Contains("SY-BUILD", sarif, StringComparison.Ordinal);
        Assert.Contains("error CS1002", sarif, StringComparison.Ordinal);
        Assert.Contains("SYT-DELETED", sarif, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckSandboxPreflight_NoTestProjects_PassesAndLeavesTheContextUntouchedAsync()
    {
        List<ToolProblem> problems = [];

        Task<int?> task = (Task<int?>)Invoke(
            "CheckSandboxPreflightAsync", new List<TestProject>(), _temp.Path, NewContext([], problems), TestContext.Current.CancellationToken)!;
        int? exit = await task;

        Assert.Null(exit);
        Assert.Empty(problems);
        Assert.False(File.Exists(SarifPath));
    }
}
