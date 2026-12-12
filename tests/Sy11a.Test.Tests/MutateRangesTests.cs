using System.Text;
using Sy11a.Gate.Affected;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class MutateRangesTests
{
    private static IReadOnlyList<ChangedLineRange> Ranges(params (int Start, int End)[] ranges)
        => [.. ranges.Select(r => new ChangedLineRange(r.Start, r.End))];

    private static (int From, int To) Offsets(string text, int start, int end)
    {
        (ChangedLineRange _, int from, int to) = Assert.Single(MutateRanges.ComputeOffsets(text, Ranges((start, end))));
        return (from, to);
    }

    [Fact]
    public void ComputeOffsets_SingleLine_SpansTheLineContent()
    {
        const string text = "a\nbb\nccc\n";

        (int from, int to) = Offsets(text, 2, 2);

        Assert.Equal((2, 4), (from, to));
        Assert.Equal("bb", text[from..to]);
        Assert.Equal('\n', text[to]);
    }

    [Fact]
    public void ComputeOffsets_MultiLine_EndsAtTheLastLinesBreak()
    {
        const string text = "ab\ncde\nf\ngh\n";

        (int from, int to) = Offsets(text, 1, 2);

        Assert.Equal(0, from);
        Assert.Equal(6, to);
        Assert.Equal("ab\ncde", text[from..to]);
    }

    [Fact]
    public void ComputeOffsets_MultiLineInTheMiddle_IsNotStartPlusLength()
    {
        const string text = "x\nab\ncde\nf\n";

        (int from, int to) = Offsets(text, 2, 3);

        Assert.Equal("ab\ncde", text[from..to]);
        Assert.Equal(2, from);
        Assert.Equal(8, to);
    }

    [Fact]
    public void ComputeOffsets_LastLineWithoutNewline_EndsAtTheTextLength()
    {
        const string text = "ab\ncd";

        (int from, int to) = Offsets(text, 2, 2);

        Assert.Equal(3, from);
        Assert.Equal(text.Length, to);
    }

    [Fact]
    public void ComputeOffsets_Crlf_CountsTheCarriageReturnInTheLineAndEndsAtTheLineFeed()
    {
        const string text = "ab\r\ncd\r\nef";

        (int firstFrom, int firstTo) = Offsets(text, 1, 1);
        (int secondFrom, int secondTo) = Offsets(text, 2, 2);

        Assert.Equal((0, 3), (firstFrom, firstTo));
        Assert.Equal('\n', text[firstTo]);
        Assert.Equal("ab\r", text[firstFrom..firstTo]);
        Assert.Equal((4, 7), (secondFrom, secondTo));
        Assert.Equal('\n', text[secondTo]);
        Assert.Equal("cd\r", text[secondFrom..secondTo]);
    }

    [Fact]
    public void ComputeOffsets_Crlf_MultiLineRangeEndsAtTheLastLinesLineFeed()
    {
        const string text = "ab\r\ncd\r\nef";

        (int from, int to) = Offsets(text, 1, 2);

        Assert.Equal((0, 7), (from, to));
        Assert.Equal("ab\r\ncd\r", text[from..to]);
    }

    [Fact]
    public void ComputeOffsets_EmptyLastLineAfterTheTrailingNewline_IsAZeroWidthSpan()
    {
        const string text = "ab\n";

        (int from, int to) = Offsets(text, 2, 2);

        Assert.Equal((3, 3), (from, to));
        Assert.Equal(text.Length, to);
    }

    [Fact]
    public void ComputeOffsets_EndLinePastTheFile_IsClampedToTheLastLine()
    {
        const string text = "ab\ncd";

        (int from, int to) = Offsets(text, 2, 99);

        Assert.Equal((3, text.Length), (from, to));
    }

    [Fact]
    public void ComputeOffsets_StartLinePastTheFile_IsSkipped()
    {
        IReadOnlyList<(ChangedLineRange Range, int From, int To)> offsets =
            MutateRanges.ComputeOffsets("ab\ncd", Ranges((1, 1), (3, 4)));

        (ChangedLineRange range, int from, int to) = Assert.Single(offsets);
        Assert.Equal(new ChangedLineRange(1, 1), range);
        Assert.Equal((0, 2), (from, to));
    }

    [Fact]
    public void ComputeOffsets_KeepsTheRangeOrder()
    {
        IReadOnlyList<(ChangedLineRange Range, int From, int To)> offsets =
            MutateRanges.ComputeOffsets("a\nb\nc\nd", Ranges((3, 3), (1, 1)));

        Assert.Equal([(4, 5), (0, 1)], offsets.Select(o => (o.From, o.To)));
    }

    [Fact]
    public void ComputeOffsets_NoRanges_ReturnsNothing()
        => Assert.Empty(MutateRanges.ComputeOffsets("ab", []));

    [Fact]
    public void ComputeOffsets_RangeBeforeLineOne_Throws()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => MutateRanges.ComputeOffsets("ab", Ranges((0, 1))));
    }

    [Fact]
    public void ComputeOffsets_BomRead_IsNotCountedWhenTheFileIsReadAsText()
    {
        using TempDirectory temp = new();
        string path = temp.Combine("Bom.cs");
        byte[] content = [.. Encoding.UTF8.GetPreamble(), .. "ab\ncd"u8.ToArray()];
        File.WriteAllBytes(path, content);

        string text = File.ReadAllText(path);
        (int from, int to) = Offsets(text, 1, 1);

        Assert.Equal((0, 2), (from, to));
    }

    // A BOM that reaches the text as a U+FEFF character is counted as one character: the offsets are
    // computed over exactly the text they are given, so the caller must pass the decoded text. This pins
    // that contract; `MutateCommand` reads with `File.ReadAllText`, which strips the BOM.
    [Fact]
    public void ComputeOffsets_LeadingBomCharacterInTheText_IsCounted()
    {
        const string text = "\U0000FEFFab\ncd";

        (int from, int to) = Offsets(text, 1, 1);

        Assert.Equal((0, 3), (from, to));
    }

    [Fact]
    public void BuildPatterns_WholeFile_IsThePrefixWithoutASpan()
    {
        IReadOnlyList<string> patterns = MutateRanges.BuildPatterns(
            "src/Lib", "src/Lib/Sub/Calc.cs", new ChangedFileLines(WholeFile: true, []), "ignored");

        Assert.Equal(["**/Sub/Calc.cs"], patterns, StringComparer.Ordinal);
    }

    [Fact]
    public void BuildPatterns_Partial_GivesOneSpanPerRange()
    {
        IReadOnlyList<string> patterns = MutateRanges.BuildPatterns(
            "src/Lib",
            "src/Lib/Calc.cs",
            new ChangedFileLines(WholeFile: false, Ranges((1, 2), (4, 4))),
            "ab\ncd\nef\ngh");

        Assert.Equal(["**/Calc.cs{0..5}", "**/Calc.cs{9..11}"], patterns, StringComparer.Ordinal);
    }

    [Fact]
    public void BuildPatterns_PartialWithNoRanges_GivesNoPatterns()
    {
        Assert.Empty(MutateRanges.BuildPatterns(
            "src/Lib", "src/Lib/Calc.cs", new ChangedFileLines(WholeFile: false, []), "ab"));
    }

    [Fact]
    public void BuildPatterns_ProjectAtTheRepositoryRoot_KeepsTheFilePath()
    {
        IReadOnlyList<string> patterns = MutateRanges.BuildPatterns(
            string.Empty, "Calc.cs", new ChangedFileLines(WholeFile: true, []), "ab");

        Assert.Equal(["**/Calc.cs"], patterns, StringComparer.Ordinal);
    }

    [Fact]
    public void MakeRelativePath_FileOutsideTheDirectory_Throws()
    {
        _ = Assert.Throws<ArgumentException>(
            () => MutateRanges.MakeRelativePath("src/Lib", "src/Lib2/Calc.cs"));
    }
}
