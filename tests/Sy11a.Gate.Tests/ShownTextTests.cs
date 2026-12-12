using System.Text;
using Markdig;

namespace Sy11a.Gate.Tests;

/// <summary>
/// Text of the repository as a report line quotes it: <see cref="ShownText.Clean"/> replaces every control, format,
/// line-separator and paragraph-separator character by '?' and keeps the length; <see cref="ShownText.Of"/> also cuts
/// to the first 200 characters, never between the halves of a surrogate pair.
/// </summary>
public sealed class ShownTextTests
{
    private static string AppendTo(Action<StringBuilder, string> write, StringBuilder sb, string text)
    {
        write(sb, text);

        return sb.ToString();
    }

    // What the writer leaves in a builder that starts with the given text.
    private static string Written(Action<StringBuilder, string> write, string text, string start = "")
        => AppendTo(write, new StringBuilder(start), text);

    private static string OnThisPlatform(string expected) => expected.Replace("\n", Environment.NewLine, StringComparison.Ordinal);

    private static string Call(string method, StringBuilder builder, string text)
    {
        return method switch
        {
            nameof(ShownText.Of) => ShownText.Of(text),
            nameof(ShownText.Clean) => ShownText.Clean(text),
            nameof(ShownText.CodeSpan) => ShownText.CodeSpan(text),
            nameof(ShownText.Markdown) => ShownText.Markdown(text),
            nameof(ShownText.MarkdownBlockLine) => ShownText.MarkdownBlockLine(text),
            nameof(ShownText.AppendLines) => AppendTo((b, t) => ShownText.AppendLines(b, t), builder, text),
            nameof(ShownText.AppendMarkdownLines) => AppendTo((b, t) => ShownText.AppendMarkdownLines(b, t), builder, text),
            nameof(ShownText.AppendMarkdownBlock) => AppendTo((b, t) => ShownText.AppendMarkdownBlock(b, t), builder, text),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
    }

    // A text and the text a report line holds.
    public static TheoryData<string, string> Texts { get; } = new()
    {
        { string.Empty, string.Empty },
        { "docs/a.md", "docs/a.md" },
        { "a b ~ é.md", "a b ~ é.md" },
        { "a\nb", "a?b" },
        { "a\rb", "a?b" },
        { "a\tb", "a?b" },
        { "a\u0001b", "a?b" },
        { "\u007f\u0085\u0000", "???" },
        { "line\r\n", "line??" },
        { "a\u001b[31mb", "a?[31mb" },
        { "a\u202Eb", "a?b" },
        { "a\u2066b\u2069", "a?b?" },
        { "a\u2028b", "a?b" },
        { "a\u2029b", "a?b" },
        { "a\u200Bb\uFEFF", "a?b?" },
        { "a\U0001F600b", "a\U0001F600b" },
        { "\uD83Dabc", "?abc" },
        { "ab\uD83Dcd", "ab?cd" },
        { "abc\uD83D", "abc?" },
        { "\uDE00abc", "?abc" },
        { "ab\uDE00cd", "ab?cd" },
        { "abc\uDE00", "abc?" },
        { "a\U000E0041b", "a??b" },
        { "a\uDE00\uD83Db", "a??b" },
        { "\uD83D\uD83D", "??" },
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public void Of_KeepsTheTextAndReplacesEveryControlCharacter(string text, string shown)
        => Assert.Equal(shown, ShownText.Of(text));

    [Theory]
    [MemberData(nameof(Texts))]
    public void Clean_ReplacesTheSameCharactersAsOf(string text, string shown)
        => Assert.Equal(shown, ShownText.Clean(text));

    // A run of 'x' of the given length, the text after it, and what Of keeps after the run: 200 characters at most,
    // cut before the replacement, and one less when character 200 would be the first half of a surrogate pair.
    public static TheoryData<int, string, string> Cuts { get; } = new()
    {
        { 200, string.Empty, string.Empty },
        { 200, "y", string.Empty },
        { 199, "\n\n", "?" },
        { 199, "\U0001F600tail", string.Empty },
        { 198, "\U0001F600tail", "\U0001F600" },
    };

    [Theory]
    [MemberData(nameof(Cuts))]
    public void Of_CutsTo200CharactersWithoutSplittingASurrogatePair(int run, string after, string kept)
    {
        string prefix = new('x', run);

        Assert.Equal(prefix + kept, ShownText.Of(prefix + after));
    }

    [Fact]
    public void Of_KeepsTheFirst199WhenAPairStraddlesThe200Boundary()
        => Assert.Equal(199, ShownText.Of(new string('x', 199) + "\U0001F600tail").Length);

    public static IEnumerable<TheoryDataRow<string>> TextsOnly => Texts.Select(row => new TheoryDataRow<string>(row.Data.Item1));

    [Theory]
    [MemberData(nameof(TextsOnly))]
    public void Clean_KeepsTheLength(string text)
        => Assert.Equal(text.Length, ShownText.Clean(text).Length);

    // A text and the lines AppendLines writes ('|' stands for the line end of the platform).
    public static TheoryData<string, string> Lines { get; } = new()
    {
        { string.Empty, "|" },
        { "\n", "|" },
        { "a\rb", "a?b|" },
        { "a\n\nb", "a|    |    b|" },
        { "a\r\n", "a|" },
        { "a\r\nb\r\n", "a|    b|" },
        { "a\nb\u001bc\u202Ed", "a|    b?c?d|" },
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void AppendLines_WritesOneLinePerPieceAndIndentsTheLaterOnes(string text, string expected)
        => Assert.Equal(expected.Replace("|", Environment.NewLine, StringComparison.Ordinal), Written((b, t) => ShownText.AppendLines(b, t), text));

    // The Clean variant keeps every blank line: only the Markdown writers drop them (#754).
    [Fact]
    public void AppendLines_StillWritesBlankLinesAsBefore()
        => Assert.Equal(string.Join(Environment.NewLine, string.Empty, "    ", "    a", "    ", "       ", "    b") + Environment.NewLine, Written((b, t) => ShownText.AppendLines(b, t), "\n\na\n\n   \nb\n"));

    [Fact]
    public void Clean_DoesNotCut()
    {
        string text = new string('x', 150) + "\n" + new string('y', 149);

        string shown = ShownText.Clean(text);

        Assert.Equal(300, shown.Length);
        Assert.Equal(new string('x', 150) + "?" + new string('y', 149), shown);
    }

    // A text and the code span that shows it exactly: the fence is one backtick longer than the longest run of
    // backticks in the text, a text that starts or ends with a backtick or a space is padded with one space on each
    // side, a text of spaces only is not, and the text is cleaned first.
    public static TheoryData<string, string> CodeSpans { get; } = new()
    {
        { string.Empty, string.Empty },
        { "src/A.cs", "`src/A.cs`" },
        { "a`b", "``a`b``" },
        { "a``b`c", "```a``b`c```" },
        { "a`b```c", "````a`b```c````" },
        { "`a", "`` `a ``" },
        { "a`", "`` a` ``" },
        { "`", "`` ` ``" },
        { " a", "`  a `" },
        { "a ", "` a  `" },
        { " ", "` `" },
        { "   ", "`   `" },
        { "a b", "`a b`" },
        { "[x](u) <b>*a*_a_|", "`[x](u) <b>*a*_a_|`" },
        { "a\\b", "`a\\b`" },
        { "a\nb", "`a?b`" },
        { "\n", "`?`" },
        { "a\u001b[31m\u202Eb", "`a?[31m?b`" },
    };

    [Theory]
    [MemberData(nameof(CodeSpans))]
    public void CodeSpan_FencesTheCleanedTextSoThatItCannotCloseTheSpan(string text, string expected)
        => Assert.Equal(expected, ShownText.CodeSpan(text));

    // Every character Markdown reads as markup gets a backslash before it.
    [Theory]
    [InlineData('\\')]
    [InlineData('`')]
    [InlineData('*')]
    [InlineData('_')]
    [InlineData('[')]
    [InlineData(']')]
    [InlineData('<')]
    [InlineData('>')]
    [InlineData('!')]
    [InlineData('&')]
    [InlineData('|')]
    [InlineData('~')]
    public void Markdown_PutsABackslashBeforeAMarkupCharacter(char markup)
        => Assert.Equal("a\\" + markup + "b", ShownText.Markdown("a" + markup + "b"));

    // A text without markup characters, and the cleaned text Markdown keeps.
    [Theory]
    [InlineData("", "")]
    [InlineData("plain text 123", "plain text 123")]
    [InlineData("# - + = . ( ) { } # $ % ^ ' \" , ; : ? / é", "# - + = . ( ) { } # $ % ^ ' \" , ; : ? / é")]
    [InlineData("1. a", "1. a")]
    [InlineData("a\nb", "a?b")]
    [InlineData("a\u001b\u202Eb", "a??b")]
    public void Markdown_KeepsEveryOtherCharacterAndCleansTheText(string text, string expected)
        => Assert.Equal(expected, ShownText.Markdown(text));

    [Fact]
    public void Markdown_EscapesEveryMarkupCharacterInARow()
        => Assert.Equal("\\[x\\](u) \\<b\\> \\*a\\* \\_a\\_ \\| \\`", ShownText.Markdown("[x](u) <b> *a* _a_ | `"));

    // A text and the lines AppendMarkdownLines writes, each line ending in '\n'. A later line is indented by four
    // spaces; on it a block starter after the leading spaces gets a backslash; the first line keeps its block starter.
    // The caller has written a prefix on the line: at the start of a line the text is written as AppendMarkdownBlock does.
    // The first line is always written, even when it is empty; a later line that is empty after the escaping is not.
    [Theory]
    [InlineData("", "\n")]
    [InlineData("\n", "\n")]
    [InlineData("a\r\nb\r\n", "a\n    b\n")]
    [InlineData("a\n\nb", "a\n    b\n")]
    [InlineData("a\n   \n  b", "a\n      b\n")]
    [InlineData("\n\nfoo", "\n    foo\n")]
    [InlineData("\nfoo", "\n    foo\n")]
    [InlineData("   \n# foo", "\n    \\# foo\n")]
    [InlineData("\n\n", "\n")]
    [InlineData("a\n   ", "a\n")]
    [InlineData("a  \nb  ", "a\n    b\n")]
    [InlineData(": a", ": a\n")]
    [InlineData("x\n: a", "x\n    \\: a\n")]
    [InlineData("x\n  :a", "x\n      \\:a\n")]
    [InlineData("a\nb\u001bc\u202Ed", "a\n    b?c?d\n")]
    [InlineData("*a*\n_b_ [x](u)", "\\*a\\*\n    \\_b\\_ \\[x\\](u)\n")]
    [InlineData("# a", "# a\n")]
    [InlineData("- a", "- a\n")]
    [InlineData("1. a", "1. a\n")]
    [InlineData("x\n# a", "x\n    \\# a\n")]
    [InlineData("x\n- a", "x\n    \\- a\n")]
    [InlineData("x\n+ a", "x\n    \\+ a\n")]
    [InlineData("x\n===", "x\n    \\===\n")]
    [InlineData("x\n  # a", "x\n      \\# a\n")]
    [InlineData("x\n   - a", "x\n       \\- a\n")]
    [InlineData("x\n1. a", "x\n    1\\. a\n")]
    [InlineData("x\n12) a", "x\n    12\\) a\n")]
    [InlineData("x\n  3. a", "x\n      3\\. a\n")]
    [InlineData("x\n12", "x\n    12\n")]
    [InlineData("x\n1a. b", "x\n    1a. b\n")]
    [InlineData("x\na - b", "x\n    a - b\n")]
    [InlineData("x\n.5", "x\n    .5\n")]
    public void AppendMarkdownLines_EscapesEachLineAndTheBlockStarterOfALaterLine(string text, string expected)
    {
        const string Prefix = "p: ";

        Assert.Equal(OnThisPlatform(Prefix + expected), Written((b, t) => ShownText.AppendMarkdownLines(b, t), text, Prefix));
    }

    [Fact]
    public void AppendMarkdownLines_ContinuesWhatTheBuilderHolds()
        => Assert.Equal(OnThisPlatform("- # a\n    \\# b\n"), Written((b, t) => ShownText.AppendMarkdownLines(b, t), "# a\n# b", "- "));

    // Markdown drops the trailing spaces (two of them are a hard line break) and keeps the leading ones.
    [Theory]
    [InlineData("a  ", "a")]
    [InlineData("a ", "a")]
    [InlineData("   ", "")]
    [InlineData("  a", "  a")]
    [InlineData("a b  ", "a b")]
    [InlineData("a\n", "a?")]
    [InlineData("*a*  ", "\\*a\\*")]
    public void Markdown_DropsTheTrailingSpaces(string text, string expected)
        => Assert.Equal(expected, ShownText.Markdown(text));

    // A text and the line MarkdownBlockLine writes: escaped, the leading and trailing spaces dropped, and a backslash
    // before the character that starts a block, or before the '.' or ')' after the digits of an ordered list.
    [Theory]
    [InlineData("", "")]
    [InlineData("x", "x")]
    [InlineData("   x", "x")]
    [InlineData("    code", "code")]
    [InlineData("x  ", "x")]
    [InlineData("   ", "")]
    [InlineData("# x", "\\# x")]
    [InlineData("  # x", "\\# x")]
    [InlineData("- x", "\\- x")]
    [InlineData("+ x", "\\+ x")]
    [InlineData("= x", "\\= x")]
    [InlineData(": x", "\\: x")]
    [InlineData("---", "\\---")]
    [InlineData("===", "\\===")]
    [InlineData("1. x", "1\\. x")]
    [InlineData("12) x", "12\\) x")]
    [InlineData("    3. x", "3\\. x")]
    [InlineData("12", "12")]
    [InlineData("1a. x", "1a. x")]
    [InlineData("a # b", "a # b")]
    [InlineData("*a* [x](u)", "\\*a\\* \\[x\\](u)")]
    [InlineData("a\nb", "a?b")]
    public void MarkdownBlockLine_EscapesTheBlockStarterAfterTheLeadingSpaces(string text, string expected)
        => Assert.Equal(expected, ShownText.MarkdownBlockLine(text));

    // A text and the lines AppendMarkdownBlock writes, each line ending in '\n': the first line as MarkdownBlockLine
    // writes it, the later ones indented by four spaces and escaped like the lines of AppendMarkdownLines. A line that
    // is empty after the escaping is never written, a leading one included; a text whose lines are all empty writes
    // the line "(empty)", so the line the caller started is still ended and is never an empty list item.
    [Theory]
    [InlineData("", "(empty)\n")]
    [InlineData("\n", "(empty)\n")]
    [InlineData("\n\n", "(empty)\n")]
    [InlineData("\n\n\n", "(empty)\n")]
    [InlineData("  \n ", "(empty)\n")]
    [InlineData("   \n  \r\n", "(empty)\n")]
    [InlineData("x\r\n", "x\n")]
    [InlineData("a  \nb  ", "a\n    b\n")]
    [InlineData("# a\n# b", "\\# a\n    \\# b\n")]
    [InlineData("    code\n  - x", "code\n      \\- x\n")]
    [InlineData("1. a\n: b", "1\\. a\n    \\: b\n")]
    [InlineData("---\n2) b", "\\---\n    2\\) b\n")]
    [InlineData("  : a\nplain", "\\: a\n    plain\n")]
    [InlineData("a\n\nb", "a\n    b\n")]
    [InlineData("a\n   \n  b", "a\n      b\n")]
    [InlineData("\n\nfoo", "foo\n")]
    [InlineData("\n  \n    # foo\nbar", "\\# foo\n    bar\n")]
    [InlineData("a\n\n", "a\n")]
    [InlineData("a\nb\u001bc\u202Ed", "a\n    b?c?d\n")]
    public void AppendMarkdownBlock_ProtectsTheFirstLineAsTheStartOfABlock(string text, string expected)
    {
        string written = Written((b, t) => ShownText.AppendMarkdownBlock(b, t), text);

        Assert.Equal(OnThisPlatform(expected), written);
    }

    [Fact]
    public void AppendMarkdownBlock_ContinuesWhatTheBuilderHolds()
        => Assert.Equal(OnThisPlatform("- \\# a\n    \\# b\n"), Written((b, t) => ShownText.AppendMarkdownBlock(b, t), "# a\n# b", "- "));

    [Theory]
    [InlineData("")]
    [InlineData("\n\n")]
    [InlineData("  \n ")]
    public void AppendMarkdownBlock_WritesTheEmptyMarkerLine_WhenTheTextHoldsNoLine(string text)
        => Assert.Equal(OnThisPlatform("- (empty)\nnext"), Written((b, t) => ShownText.AppendMarkdownBlock(b, t), text, "- ") + "next");

    [Theory]
    [InlineData("\n\n")]
    [InlineData("  \n ")]
    public void AppendMarkdownLines_WritesOneEmptyFirstLine_ForABlankTextAfterAnOpenLine(string text)
        => Assert.Equal(OnThisPlatform("- \n"), Written((b, t) => ShownText.AppendMarkdownLines(b, t), text, "- "));

    // At the start of a line (an empty builder, or one ending in a newline) AppendMarkdownLines writes the text as
    // AppendMarkdownBlock does: the first line cannot start a heading, a list, a quote, a break or a fence (#793).
    private static readonly string[] _blockTags = ["<h1", "<h2", "<h3", "<h4", "<h5", "<h6", "<ul", "<ol", "<li", "<blockquote", "<hr", "<pre"];

    private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().UseAutoLinks().UseTaskLists().Build();

    [Theory]
    [InlineData("", "")]
    [InlineData("", "line\n")]
    [InlineData("# h", "")]
    [InlineData("# h", "line\n")]
    [InlineData("## h\nrest", "")]
    [InlineData("- x", "")]
    [InlineData("- x", "line\n")]
    [InlineData("+ x\n+ y", "line\n")]
    [InlineData("1. x", "")]
    [InlineData("1) x", "line\n")]
    [InlineData("> q", "")]
    [InlineData("> q", "line\n")]
    [InlineData("***", "")]
    [InlineData("***", "line\n")]
    [InlineData("---", "")]
    [InlineData("```", "")]
    [InlineData("```\ncode", "line\n")]
    [InlineData("    code", "")]
    public void AppendMarkdownLines_AtTheStartOfALine_WritesWhatAppendMarkdownBlockWrites(string text, string start)
    {
        string lines = Written((b, t) => ShownText.AppendMarkdownLines(b, t), text, start);

        Assert.Equal(Written((b, t) => ShownText.AppendMarkdownBlock(b, t), text, start), lines);

        string html = Markdown.ToHtml(lines[start.Length..], _pipeline);

        Assert.All(_blockTags, tag => Assert.DoesNotContain(tag, html, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("\n \n", "")]
    [InlineData("", "line\n")]
    [InlineData("\n \n", "line\n")]
    public void AppendMarkdownLines_AtTheStartOfALine_WritesTheEmptyMarkerForABlankText(string text, string start)
        => Assert.Equal(OnThisPlatform(start + "(empty)\n"), Written((b, t) => ShownText.AppendMarkdownLines(b, t), text, start));

    [Fact]
    public void AppendMarkdownLines_AfterAPrefix_KeepsTheFirstLineAsItWas()
        => Assert.Equal(OnThisPlatform("- x: # a\n    \\- b\n"), Written((b, t) => ShownText.AppendMarkdownLines(b, t), "# a\n- b", "- x: "));

    [Theory]
    [InlineData(nameof(ShownText.Of))]
    [InlineData(nameof(ShownText.Clean))]
    [InlineData(nameof(ShownText.CodeSpan))]
    [InlineData(nameof(ShownText.Markdown))]
    [InlineData(nameof(ShownText.MarkdownBlockLine))]
    [InlineData(nameof(ShownText.AppendLines))]
    [InlineData(nameof(ShownText.AppendMarkdownLines))]
    [InlineData(nameof(ShownText.AppendMarkdownBlock))]
    public void EveryMethod_RefusesANullText(string method)
        => _ = Assert.Throws<ArgumentNullException>(() => Call(method, new StringBuilder(), null!));

    [Theory]
    [InlineData(nameof(ShownText.AppendLines))]
    [InlineData(nameof(ShownText.AppendMarkdownLines))]
    [InlineData(nameof(ShownText.AppendMarkdownBlock))]
    public void EveryAppender_RefusesANullBuilder(string method)
        => _ = Assert.Throws<ArgumentNullException>(() => Call(method, null!, "a"));
}
