using System.Text.Json;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// #1368 C3: the three arms of AffectedContextResult. Only Empty(...) is the empty change set arm (IsEmptyChangeSet) and
// writes the nothing-affected report; the context arm and the failure arm write nothing (null). The report write goes to
// the console, so the class runs in the serial console collection.
[Collection(ConsoleCollection.Name)]
public sealed class AffectedContextResultTests : IDisposable
{
    private static readonly ChangeSet _empty = new("origin/master", "abc123", []);

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string OutputPath => _temp.Combine("out", "check.sarif");

    private static AffectedContext Context()
        => new("/repo/Fixture.slnx", "/tool/sy11a-test.targets", _empty, NoChangeInputs.Analysis(), new ProjectGraph(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)));

    [Fact]
    public void Empty_IsTheEmptyChangeSetArmWithNoContextAndNoFailure()
    {
        AffectedContextResult result = AffectedContextResult.Empty(_empty, NoChangeInputs.Analysis());

        Assert.True(result.IsEmptyChangeSet);
        Assert.Null(result.Context);
        Assert.Null(result.Failure);
    }

    [Fact]
    public void Ok_IsNotTheEmptyChangeSetArmAndWritesNoReport()
    {
        AffectedContextResult result = AffectedContextResult.Ok(Context());

        Assert.False(result.IsEmptyChangeSet);
        Assert.Null(result.WriteEmptyChangeSetReport(OutputPath, _temp.Path));
        Assert.False(File.Exists(OutputPath));
    }

    [Fact]
    public void Fail_IsNotTheEmptyChangeSetArmAndWritesNoReport()
    {
        AffectedContextResult result = AffectedContextResult.Fail(AffectedContextFailure.Git(new AffectedException("git diff failed")));

        Assert.False(result.IsEmptyChangeSet);
        Assert.Null(result.WriteEmptyChangeSetReport(OutputPath, _temp.Path));
        Assert.False(File.Exists(OutputPath));
    }

    // The empty arm writes the nothing-affected report (exit 0) with its change set.
    [Fact]
    public async Task Empty_WritesTheNothingAffectedReportAsync()
    {
        AffectedContextResult result = AffectedContextResult.Empty(_empty, NoChangeInputs.Analysis());
        TextWriter original = Console.Out;
        await using StringWriter captured = new();
        Console.SetOut(captured);
        int? exitCode;
        try
        {
            exitCode = result.WriteEmptyChangeSetReport(OutputPath, _temp.Path);
        }
        finally
        {
            Console.SetOut(original);
        }

        Assert.Equal(0, exitCode);
        using JsonDocument report = JsonDocument.Parse(await File.ReadAllTextAsync(OutputPath, TestContext.Current.CancellationToken));
        JsonElement properties = report.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("properties");
        Assert.Equal("nothing-affected", properties.GetProperty("sy11a.status").GetString());
        Assert.Equal("abc123", properties.GetProperty("sy11a.base").GetProperty("sha").GetString());
        Assert.Empty(properties.GetProperty("sy11a.changedFiles").EnumerateArray());
        Assert.Contains($"sarif: {OutputPath}", captured.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_RefusesANullChangeSetOrAnalysis()
    {
        _ = Assert.Throws<ArgumentNullException>(() => AffectedContextResult.Empty(null!, NoChangeInputs.Analysis()));
        _ = Assert.Throws<ArgumentNullException>(() => AffectedContextResult.Empty(_empty, null!));
    }
}
