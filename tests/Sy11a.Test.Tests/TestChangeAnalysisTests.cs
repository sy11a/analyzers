using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Tests;

public sealed class TestChangeAnalysisTests
{
    private static ChangedLines NoChangedLines()
        => new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal), NoRepositoryRoot.Value);

    [Fact]
    public void ToFindings_GivesOneSytDeletedNotePerDeletedTest()
    {
        TestChangeAnalysis analysis = new(
            [
                new DeletedTest("N.C.A", "src/T.cs", 12, DeletedTestReason.Removed),
                new DeletedTest("N.C.B", "src/U.cs", 30, DeletedTestReason.Removed),
            ],
            new HashSet<string>(StringComparer.Ordinal),
            NoChangedLines(),
            []);

        List<Finding> findings = analysis.ToFindings();

        Assert.Equal(2, findings.Count);
        Finding first = findings[0];
        Assert.Equal("SYT-DELETED", first.RuleId);
        Assert.Equal("note", first.Level);
        Assert.Equal("src/T.cs", first.Path);
        Assert.Equal(12, first.StartLine);
        Assert.Contains("N.C.A", first.Message, StringComparison.Ordinal);
        Assert.Contains("R-073", first.Message, StringComparison.Ordinal);
        Assert.Equal("src/U.cs", findings[1].Path);
        Assert.Equal(30, findings[1].StartLine);
        Assert.Contains("N.C.B", findings[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToFindings_ForASkippedTest_SaysItWasDisabledWithSkip()
    {
        TestChangeAnalysis analysis = new(
            [new DeletedTest("N.C.A", "src/T.cs", 12, DeletedTestReason.Skipped)],
            new HashSet<string>(StringComparer.Ordinal),
            NoChangedLines(),
            []);

        Finding finding = Assert.Single(analysis.ToFindings());

        Assert.Equal("SYT-DELETED", finding.RuleId);
        Assert.Equal("src/T.cs", finding.Path);
        Assert.Equal(12, finding.StartLine);
        Assert.StartsWith("test N.C.A was disabled with Skip at src/T.cs:12; ", finding.Message, StringComparison.Ordinal);
        Assert.Contains("R-073", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToFindings_WithNoDeletedTests_IsEmpty()
    {
        TestChangeAnalysis analysis = new([], new HashSet<string>(StringComparer.Ordinal), NoChangedLines(), []);

        Assert.Empty(analysis.ToFindings());
    }
}
