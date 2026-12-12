using System.Reflection;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The CALL SITE of the Nothing-affected exit (#1233, fix1): `CheckCommand.ResolveSelectionForAffectedAsync` takes the NothingAffected exit when the graph
// selects nothing, unless some test project DECLARES a read of a changed file (a catalog file no project owns): then the run goes on, and the widening
// adds the declaring project. The rows of DeclaredReadSelectionTests reach the seam directly; these rows go through the call site (private, reached by
// reflection like CheckCommandAnalyzerEdgeTests does), the one that would keep exiting early if it never asked the declarations. Both rows fail on the
// base commit: the method has no run-dir parameter there, so the reflected call does not bind.
[Collection(ConsoleCollection.Name)]
public sealed class CheckCommandDeclaredReadTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string CatalogTests => _temp.Combine("tests", "Catalog.SmallTests", "Catalog.SmallTests.csproj");

    private async Task<(int? EarlyExit, bool GraphKept, AffectedKind Kind)> ResolveAsync(string changedFile, string declared)
    {
        _ = _temp.WriteFile(
            Path.Combine("run", "graph", "a.reads.txt"),
            CatalogTests + "\n" + _temp.Combine(declared) + "\n");
        AffectedContext context = new(
            _temp.Path,
            _temp.Combine("targets.props"),
            new ChangeSet("origin/master", "abc123def456", [changedFile]),
            new TestChangeAnalysis(
                [],
                new HashSet<string>(StringComparer.Ordinal),
                new ChangedLines(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal), NoRepositoryRoot.Value),
                []),
            new ProjectGraph(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [CatalogTests] = [] }));
        object?[] arguments = [context, _temp.Combine("run", "graph"), _temp.Combine("out", "check.sarif"), _temp.Path];
        MethodInfo method = typeof(CheckCommand).GetMethod("ResolveSelectionForAffectedAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(method);

        TextWriter original = Console.Out;
        await using StringWriter captured = new();
        Console.SetOut(captured);
        try
        {
            Task task = (Task)method.Invoke(null, arguments)!;
            await task;
            object result = task.GetType().GetProperty("Result")!.GetValue(task)!;
            Type tuple = result.GetType();
            AffectedSelection selection = (AffectedSelection)tuple.GetField("Item1")!.GetValue(result)!;
            object? graph = tuple.GetField("Item2")!.GetValue(result);
            int? earlyExit = (int?)tuple.GetField("Item3")!.GetValue(result);
            return (earlyExit, graph is not null, selection.Kind);
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    // A change set of one catalog file no project owns: the graph says Nothing, a project declares the file, so no early exit and the graph goes on.
    [Fact]
    public async Task ANothingSelectionWithADeclaredRead_DoesNotTakeTheNothingAffectedExitAsync()
    {
        (int? earlyExit, bool graphKept, AffectedKind kind) = await ResolveAsync("catalog/rules.json", "catalog/rules.json");

        Assert.Equal(AffectedKind.Nothing, kind);
        Assert.Null(earlyExit);
        Assert.True(graphKept);
    }

    // The same change set with nothing declaring it keeps the exit: the report is written and the graph is dropped.
    [Fact]
    public async Task ANothingSelectionWithoutADeclaredRead_TakesTheNothingAffectedExitAsync()
    {
        (int? earlyExit, bool graphKept, AffectedKind kind) = await ResolveAsync("catalog/rules.json", "catalog/other.json");

        Assert.Equal(AffectedKind.Nothing, kind);
        Assert.True(earlyExit is not null);
        Assert.False(graphKept);
    }
}
