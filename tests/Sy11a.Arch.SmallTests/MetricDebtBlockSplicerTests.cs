using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The text splice of <c>debt</c> (0004 R-066): only the top-level <c>metric_debt</c> block changes, the rest of the file stays byte-identical.
/// </summary>
public sealed class MetricDebtBlockSplicerTests
{
    private const string Head = "version: 1\nlayers:\n  Core:\n    namespaces: [\"App\"]\n";

    private const string Tail = "rules:\n  - from: \"Core\"\n    to: [\"@dotnet-core\"]\n    principle: \"observed\"\n";

    private const string OneEntry =
        "metric_debt:\n"
        + "  - project: \"App\"\n"
        + "    symbol: \"M:App.Rules.Validate(System.Int32)\"\n"
        + "    cyclomatic_complexity: 31\n";

    private const string TwoEntries = OneEntry
        + "  - project: \"App\"\n"
        + "    symbol: \"T:App.Rules\"\n"
        + "    maintainability_index: 7\n"
        + "    class_coupling: 120\n";

    private static readonly MetricDebtDraftEntry _validate = Draft.Debt("App", "M:App.Rules.Validate(System.Int32)", cyclomatic: 31);

    private static readonly MetricDebtDraftEntry _rules = Draft.Debt("App", "T:App.Rules", maintainability: 7, coupling: 120);

    private static void AssertParses(string text)
    {
        ManifestParseResult parsed = ManifestParser.Parse("/work/architecture.yaml", SourceText.From(text));
        Assert.True(parsed.Success, string.Join("; ", parsed.Problems.Select(p => p.Message)) + "\n" + text);
    }

    [Fact]
    public void Splice_UnchangedEntriesReproduceTheOriginalWithTheBlockInTheMiddle()
    {
        const string Original = Head + TwoEntries + Tail;

        string result = MetricDebtBlockSplicer.Splice(Original, [_validate, _rules]);

        Assert.Equal(Original, result);
        AssertParses(result);
    }

    [Fact]
    public void Splice_UnchangedEntriesReproduceTheOriginalWithTheBlockAtTheEnd()
    {
        const string Original = Head + Tail + TwoEntries;

        string result = MetricDebtBlockSplicer.Splice(Original, [_validate, _rules]);

        Assert.Equal(Original, result);
        AssertParses(result);
    }

    [Fact]
    public void Splice_ChangedEntriesReplaceOnlyTheBlock()
    {
        const string Original = Head + TwoEntries + Tail;

        string result = MetricDebtBlockSplicer.Splice(Original, [_validate with { CyclomaticComplexity = 20 }]);

        Assert.Equal(Head + OneEntry.Replace("31", "20", StringComparison.Ordinal) + Tail, result);
        AssertParses(result);
    }

    [Fact]
    public void Splice_BlankLinesAndColumnZeroCommentsAfterTheBlockArePreservedExactly()
    {
        const string Between = "\n\n# the rules follow\n\n";
        const string Original = Head + TwoEntries + Between + Tail;

        string unchanged = MetricDebtBlockSplicer.Splice(Original, [_validate, _rules]);
        string changed = MetricDebtBlockSplicer.Splice(Original, [_validate]);

        Assert.Equal(Original, unchanged);
        Assert.Equal(Head + OneEntry + Between + Tail, changed);
        AssertParses(changed);
    }

    [Fact]
    public void Splice_ACommentBeforeTheBlockStaysAndAColumnZeroCommentWithMoreBlockLinesAfterItIsInsideTheBlock()
    {
        const string Original = Head + "# debt, recorded 2026-10\n"
            + OneEntry
            + "# the second entry\n"
            + "  - project: \"App\"\n"
            + "    symbol: \"T:App.Rules\"\n"
            + "    maintainability_index: 7\n"
            + "    class_coupling: 120\n"
            + Tail;

        string result = MetricDebtBlockSplicer.Splice(Original, [_validate, _rules]);

        Assert.Equal(Head + "# debt, recorded 2026-10\n" + TwoEntries + Tail, result);
        AssertParses(result);
    }

    [Fact]
    public void Splice_ACrLfFileStaysCrLfThroughout()
    {
        string original = (Head + TwoEntries + "\n# the rules follow\n" + Tail).Replace("\n", "\r\n", StringComparison.Ordinal);

        string changed = MetricDebtBlockSplicer.Splice(original, [_validate with { CyclomaticComplexity = 20 }, _rules]);
        string unchanged = MetricDebtBlockSplicer.Splice(original, [_validate, _rules]);
        string appended = MetricDebtBlockSplicer.Splice((Head + Tail).Replace("\n", "\r\n", StringComparison.Ordinal), [_validate]);

        Assert.Equal(original, unchanged);
        Assert.Equal(original.Replace("cyclomatic_complexity: 31", "cyclomatic_complexity: 20", StringComparison.Ordinal), changed);
        Assert.Equal((Head + Tail + OneEntry).Replace("\n", "\r\n", StringComparison.Ordinal), appended);
        foreach (string text in new[] { changed, appended })
        {
            Assert.Equal(text.Count(c => c is '\n'), text.Count(c => c is '\r'));
            Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
            AssertParses(text);
        }
    }

    [Fact]
    public void Splice_TheFlowFormEmptyListIsReplaced()
    {
        const string Original = Head + "metric_debt: []\n" + Tail;

        string result = MetricDebtBlockSplicer.Splice(Original, [_validate]);

        Assert.Equal(Head + OneEntry + Tail, result);
        AssertParses(result);
    }

    [Fact]
    public void Splice_AMissingBlockIsAppendedAtTheEnd()
    {
        const string Original = Head + Tail;

        string result = MetricDebtBlockSplicer.Splice(Original, [_validate, _rules]);

        Assert.Equal(Original + TwoEntries, result);
        AssertParses(result);
    }

    [Fact]
    public void Splice_AFileWithoutATrailingNewlineGetsExactlyOneBeforeTheAppendedBlock()
    {
        string original = (Head + Tail).TrimEnd('\n');

        string result = MetricDebtBlockSplicer.Splice(original, [_validate]);

        Assert.Equal(original + "\n" + OneEntry, result);
        AssertParses(result);
    }

    [Fact]
    public void Splice_AnEmptyEntryListRemovesTheBlockAndNothingElse()
    {
        const string Between = "\n# the rules follow\n";

        string inTheMiddle = MetricDebtBlockSplicer.Splice(Head + TwoEntries + Between + Tail, []);
        string atTheEnd = MetricDebtBlockSplicer.Splice(Head + Tail + TwoEntries, []);
        string flow = MetricDebtBlockSplicer.Splice(Head + "metric_debt: []\n" + Tail, []);

        Assert.Equal(Head + Between + Tail, inTheMiddle);
        Assert.Equal(Head + Tail, atTheEnd);
        Assert.Equal(Head + Tail, flow);
        AssertParses(inTheMiddle);
        AssertParses(atTheEnd);
        AssertParses(flow);
    }

    [Fact]
    public void Splice_AnEmptyEntryListWithoutABlockChangesNothing()
    {
        const string Original = Head + Tail;

        Assert.Equal(Original, MetricDebtBlockSplicer.Splice(Original, []));
    }

    [Fact]
    public void Splice_AKeyThatMerelyStartsWithMetricDebtIsNotTheBlock()
    {
        const string Original = Head + "metric_debt_note: \"later\"\n" + Tail;

        string result = MetricDebtBlockSplicer.Splice(Original, [_validate]);

        Assert.Equal(Original + OneEntry, result);
        Assert.Contains("metric_debt_note: \"later\"\n", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Splice_AnIndentedMetricDebtKeyIsNotTheBlock()
    {
        const string Original = Head + Tail + "  # metric_debt: nothing here\n";

        string result = MetricDebtBlockSplicer.Splice(Original, [_validate]);

        Assert.Equal(Original + OneEntry, result);
    }
}
