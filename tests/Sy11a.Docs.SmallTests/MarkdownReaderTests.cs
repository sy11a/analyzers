using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sy11a.Docs.Markdown;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The Markdown facts of case 0009 R-030 and R-130 (Markdig, plain CommonMark): <c>@</c> imports outside code, links, headings and code
/// spans, each with its line and column in the file (after the frontmatter); CRLF and a byte order mark give the same facts.
/// </summary>
public sealed class MarkdownReaderTests
{
    // A document with every kind of fact, the frontmatter included.
    private const string Everything =
        "---\ntitle: x @front.md\n---\n# Title `code` @head.md\n\nSee @docs/a.md and [link](docs/b.md) with `@not.md`.\n\n"
        + "![image](img/c.png) and [ref][r] and <https://example.com/d>\n\n```\n@fenced.md [x](fenced.md)\n```\n\n"
        + "Setext @setext.md\n======\n\n[r]: docs/r.md\n";

    private static MarkdownFacts Read(string text) => MarkdownReader.Read(FrontmatterSplitter.Split(text));

    private static string At(int line, int column)
        => line.ToString(CultureInfo.InvariantCulture) + ":" + column.ToString(CultureInfo.InvariantCulture);

    // Every fact of a document as one list of "kind fact" lines, in the order of the kinds and then of the document.
    private static string[] AllFacts(string text)
    {
        MarkdownFacts facts = Read(text);
        return
        [
            .. facts.Imports.Select(import => "import " + import.Path + " " + At(import.Line, import.Column)),
            .. facts.Links.Select(link => string.Join(' ', "link", link.Url, link.Kind, link.IsImage ? "image" : "link", At(link.Line, link.Column))),
            .. facts.Headings.Select(heading => "heading " + heading.Level.ToString(CultureInfo.InvariantCulture) + " " + heading.Text + " " + heading.Line.ToString(CultureInfo.InvariantCulture)),
            .. facts.CodeSpans.Select(span => "code " + span.Content + " " + At(span.Line, span.Column)),
        ];
    }

    // The facts of one kind ("import", "link", "heading", "code"), without the kind.
    private static string[] Facts(string kind, string text)
        => [.. AllFacts(text).Where(fact => fact.StartsWith(kind + " ", StringComparison.Ordinal)).Select(fact => fact[(kind.Length + 1)..])];

    public static TheoryData<string, string, string[]> Cases { get; } = new()
    {
        { "import", "@AGENTS.md", ["AGENTS.md 1:1"] },
        { "import", "See @docs/a.md and @b.md\n", ["docs/a.md 1:5", "b.md 1:20"] },
        { "import", "line one\n@a.md\n", ["a.md 2:1"] },
        { "import", "x\t@a.md\n", ["a.md 1:3"] },
        { "import", "@my\\ file.md\n", ["my file.md 1:1"] },
        { "import", "@../up.md and @~/home.md and @/abs.md\n", ["../up.md 1:1", "~/home.md 1:15", "/abs.md 1:30"] },
        // An @ that follows a character is no import: an address, an escape.
        { "import", "mail a@b.md\n", [] },
        { "import", "\\@a.md\n", [] },
        // An @ in a code span is no import, but the text around the span still is.
        { "import", "`@a.md`\n", [] },
        { "import", "``@a.md``\n", [] },
        { "import", "Use `x @a.md` and @b.md\n", ["b.md 1:19"] },
        { "import", "`@a.md` @b.md\n", ["b.md 1:9"] },
        // An @ in fenced or indented code, or in an HTML block, is no import.
        { "import", "```\n@a.md\n```\n", [] },
        { "import", "~~~md\n@a.md\n~~~\n", [] },
        { "import", "```\n@a.md\n", [] },
        { "import", "text\n\n    @a.md\n", [] },
        { "import", "<!-- @a.md -->\n", [] },
        { "import", "<div>\n@a.md\n</div>\n", [] },
        // Headings, list items and block quotes hold imports.
        { "import", "# Title @a.md\n", ["a.md 1:9"] },
        { "import", "Title @a.md\n===\n", ["a.md 1:7"] },
        { "import", "- @a.md\n", ["a.md 1:3"] },
        { "import", "> @a.md\n", ["a.md 1:3"] },
        // An import in the frontmatter is no import, and the lines after it count from the top of the file.
        { "import", "---\ntitle: @front.md\n---\n@a.md\n", ["a.md 4:1"] },
        { "import", "---\ntitle: x\n---\n\n```\n@a.md\n```\n@b.md\n", ["b.md 8:1"] },
        { "link", "[a](docs/a.md)", ["docs/a.md Inline link 1:1"] },
        { "link", "x ![i](img.png)", ["img.png Inline image 1:3"] },
        { "link", "[a](docs/a.md#part \"title\")", ["docs/a.md#part Inline link 1:1"] },
        { "link", "[a](<docs/a b.md>)", ["docs/a b.md Inline link 1:1"] },
        { "link", "[a][r]\n\n[r]: docs/r.md\n", ["docs/r.md Reference link 1:1"] },
        { "link", "[r][]\n\n[r]: docs/r.md\n", ["docs/r.md Reference link 1:1"] },
        { "link", "[r]\n\n[r]: docs/r.md\n", ["docs/r.md Reference link 1:1"] },
        { "link", "![i][r]\n\n[r]: img/r.png\n", ["img/r.png Reference image 1:1"] },
        { "link", "go <https://example.com/a>", ["https://example.com/a Autolink link 1:4"] },
        { "link", "line one\n[a](a.md) [b](b.md)\n", ["a.md Inline link 2:1", "b.md Inline link 2:11"] },
        // A reference that is not defined, and a link in code, are no links.
        { "link", "[undefined]\n", [] },
        { "link", "`[a](a.md)`\n", [] },
        { "link", "```\n[a](a.md)\n```\n", [] },
        { "link", "<docs/a.md>\n", [] },
        // A link inside a comment is no link: the comment is raw text of the document.
        { "link", "<!-- [a](a.md) -->\n", [] },
        { "link", "text <!-- [a](a.md) --> more\n", [] },
        // The lines after a frontmatter count from the top of the file.
        { "link", "---\na: 1\n---\n[a](a.md)\n", ["a.md Inline link 4:1"] },
        { "heading", "# One\n", ["1 One 1"] },
        { "heading", "# One\n\n## Two `code` *em*\n\nSetext\n======\n", ["1 One 1", "2 Two code em 3", "1 Setext 5"] },
        { "heading", "Sub\n---\n", ["2 Sub 1"] },
        { "heading", "### [Link](a.md) text\n", ["3 Link text 1"] },
        { "heading", "#NoSpace\n", [] },
        { "heading", "    # indented code\n", [] },
        { "heading", "```\n# fenced\n```\n", [] },
        { "heading", "---\na: 1\n---\n# After\n", ["1 After 4"] },
        // The last line without a line end, an import and a heading on it.
        { "import", "a\nb\n@c.md", ["c.md 3:1"] },
        { "import", "a\n\nSee @c.md", ["c.md 3:5"] },
        { "heading", "text\n\n# Last", ["1 Last 3"] },
        { "heading", "a\n\nSetext\n===", ["1 Setext 3"] },
        // CRLF line ends: the '\r' is never part of a reported position, and the lines count as with LF.
        { "import", "a\r\n@b.md\r\n", ["b.md 2:1"] },
        { "import", "a\r\n\r\nSee @b.md and @c.md\r\n", ["b.md 3:5", "c.md 3:15"] },
        { "heading", "a\r\n\r\n# H\r\n", ["1 H 3"] },
        { "heading", "S\r\n===\r\nT\r\n---\r\n", ["1 S 1", "2 T 3"] },
        { "import", "---\r\nt: 1\r\n---\r\n@a.md\r\n", ["a.md 4:1"] },
        { "import", "---\rt: 1\r---\r@a.md\r", ["a.md 4:1"] },
        { "code", "`x`", ["x 1:1"] },
        { "code", "a `x` b ``y`z``", ["x 1:3", "y`z 1:9"] },
        { "code", "line one\nsee `x/y.md`\n", ["x/y.md 2:5"] },
        { "code", "```\n`x`\n```\n", [] },
        { "code", "---\na: 1\n---\n`x`\n", ["x 4:1"] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Read_FindsTheFactsOfAKindWithTheirPlace(string kind, string text, IEnumerable<string> expected)
        => Assert.Equal(expected, Facts(kind, text), StringComparer.Ordinal);

    // The lines of the hostile-input document (#776): a heading with a link, a paragraph with an import, a heading with a code span and a link.
    private static readonly string[] _hostileLines =
    [
        "# One [l1](x.md)",
        string.Empty,
        "See @imp.md here",
        string.Empty,
        "## Two `code` [l2](y.md)",
        "[l3](z.md)",
    ];

    // The line ends between the lines of the hostile document: the same lines whichever way they end.
    public static TheoryData<string, string, string, string, string> LineEnds { get; } = new()
    {
        { "\n", "\n", "\n", "\n", "\n" },
        { "\r\n", "\r\n", "\r\n", "\r\n", "\r\n" },
        { "\r", "\r", "\r", "\r", "\r" },
        { "\r", "\r\n", "\n", "\r", "\r\n" },
        { "\n", "\r", "\r\n", "\r\n", "\r" },
    };

    private static string HostileText(params string[] ends)
        => string.Concat(_hostileLines.Select((line, i) => line + (i < ends.Length ? ends[i] : string.Empty)));

    [Theory]
    [MemberData(nameof(LineEnds))]
    public void Read_HeadingsImportsLinksAndCodeSpansCountLinesTheSameWhateverTheLineEnds(string end1, string end2, string end3, string end4, string end5)
    {
        string text = HostileText(end1, end2, end3, end4, end5);

        Assert.Equal(["imp.md 3:5"], Facts("import", text), StringComparer.Ordinal);
        Assert.Equal(["1 One l1 1", "2 Two code l2 5"], Facts("heading", text), StringComparer.Ordinal);
        Assert.Equal(["x.md Inline link 1:7", "y.md Inline link 5:15", "z.md Inline link 6:1"], Facts("link", text), StringComparer.Ordinal);
        Assert.Equal(["code 5:8"], Facts("code", text), StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(LineEnds))]
    public void Read_AHeadingAndALinkOnTheSameLineReportTheSameLine(string end1, string end2, string end3, string end4, string end5)
    {
        MarkdownFacts facts = Read(HostileText(end1, end2, end3, end4, end5));

        Assert.Equal(facts.Headings[0].Line, facts.Links[0].Line);
        Assert.Equal(facts.Headings[1].Line, facts.Links[1].Line);
        Assert.Equal(facts.Headings[1].Line, facts.CodeSpans[0].Line);
    }

    [Fact]
    public void Read_ADocumentWithEveryKindOfFactGivesThemAllInTheOrderOfTheDocument()
    {
        Assert.Equal(["head.md 4:16", "docs/a.md 6:5", "setext.md 14:8"], Facts("import", Everything), StringComparer.Ordinal);
        Assert.Equal(
            ["docs/b.md Inline link 6:20", "img/c.png Inline image 8:1", "docs/r.md Reference link 8:25", "https://example.com/d Autolink link 8:38"],
            Facts("link", Everything), StringComparer.Ordinal);
        Assert.Equal(["1 Title code @head.md 4", "1 Setext @setext.md 14"], Facts("heading", Everything), StringComparer.Ordinal);
        Assert.Equal(["code 4:9", "@not.md 6:43"], Facts("code", Everything), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("\r\n", "")]
    [InlineData("\n", "\uFEFF")]
    [InlineData("\r\n", "\uFEFF")]
    public void Read_CrlfAndAByteOrderMarkGiveTheSameFacts(string newline, string prefix)
    {
        string text = prefix + Everything.Replace("\n", newline, StringComparison.Ordinal);

        Assert.Equal(AllFacts(Everything), AllFacts(text), StringComparer.Ordinal);
    }

    [Fact]
    public void Read_ADocumentOfTwentyThousandHeadingsAndImportsIsReadInBoundedTime()
    {
        // A wall-clock bound: #759 asks for a bounded-time guard against the quadratic scan, and Stopwatch is not banned in the small tier.
        // Each of the 20000 blocks is four lines: a heading, a blank line, a paragraph with an import, a blank line. The body is about
        // 2.8 MB; a scan of the body from its start for each heading and each import would take about a minute, a line index a moment.
        const int blocks = 20_000;
        StringBuilder body = new();
        for (int i = 0; i < blocks; i++)
        {
            string number = i.ToString(CultureInfo.InvariantCulture);
            _ = body.Append("## Heading number ").Append(number).Append(" with some padding text to fill the line\n\n");
            _ = body.Append("See @docs/file-").Append(number).Append(".md and then some more padding text to fill the line\n\n");
        }

        SplitDocument document = FrontmatterSplitter.Split(body.ToString());
        Stopwatch clock = Stopwatch.StartNew();

        MarkdownFacts facts = MarkdownReader.Read(document);

        clock.Stop();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "read took " + clock.Elapsed.ToString("c", CultureInfo.InvariantCulture));
        Assert.True(body.Length > 2_700_000);
        Assert.Equal(blocks, facts.Headings.Count);
        Assert.Equal(blocks, facts.Imports.Count);
        MarkdownHeading lastHeading = facts.Headings[^1];
        MarkdownImport lastImport = facts.Imports[^1];
        Assert.Equal((blocks * 4) - 3, lastHeading.Line);
        Assert.Equal(("docs/file-19999.md", (blocks * 4) - 1, 5), (lastImport.Path, lastImport.Line, lastImport.Column));
    }

    // The imports as "path line:column", the way ReadImports and Read give them.
    private static string[] ImportLines(IEnumerable<MarkdownImport> imports)
        => [.. imports.Select(import => import.Path + " " + At(import.Line, import.Column))];

    public static TheoryData<string> ImportDocuments { get; } = new()
    {
        { Everything },
        { string.Empty },
        { "no imports here\n" },
        { "@AGENTS.md" },
        { "---\ntitle: x @front.md\n---\n# Title @a.md\n\nSee @docs/b.md and `@no.md`.\n" },
        { "---\ntitle: x\n---\n\n```\n@fenced.md\n```\n~~~md\n@tilde.md\n~~~\n    @indented.md\n<!-- @html.md -->\n@yes.md\n" },
        { "# H @h1.md\nSetext @h2.md\n===\n- @list.md\n> @quote.md\nmail a@b.md and \\@escaped.md\n" },
        { "[link @in.md](x.md) `span @s.md` ``@d.md`` @after.md\n" },
        { "@a.md\r\n\r\n# T @b.md\r\n```\r\n@c.md\r\n```\r\n@d.md\r\n" },
        { "@a.md\r\r# T @b.md\r```\r@c.md\r```\r@d.md\r" },
        { "@a.md\r\n# T @b.md\r`x`\n@c.md\r\n" },
        { "\uFEFF@a.md\n@b.md\n" },
        { "---\ntitle: x\n---\n@a.md\n" },
    };

    [Theory]
    [MemberData(nameof(ImportDocuments))]
    public void ReadImports_GivesExactlyTheImportsOfRead(string text)
    {
        SplitDocument document = FrontmatterSplitter.Split(text);

        IReadOnlyList<MarkdownImport> readImports = MarkdownReader.ReadImports(document);

        Assert.Equal(MarkdownReader.Read(document).Imports, readImports);
    }

    [Theory]
    [MemberData(nameof(LineEnds))]
    public void ReadImports_ReportsTheSamePlaceWhateverTheLineEnds(string end1, string end2, string end3, string end4, string end5)
    {
        SplitDocument document = FrontmatterSplitter.Split(HostileText(end1, end2, end3, end4, end5));

        Assert.Equal(["imp.md 3:5"], ImportLines(MarkdownReader.ReadImports(document)), StringComparer.Ordinal);
    }

    [Fact]
    public void ReadImports_FindsNothingInCodeFrontmatterOrSpans()
        => Assert.Empty(MarkdownReader.ReadImports(FrontmatterSplitter.Split("---\na: @f.md\n---\n`@s.md`\n\n```\n@c.md\n```\n")));

    // The plain text of the links of a document, in the order of the document (slice 9): the text of the label without its markup, the
    // text of an image is its alt text, and the text of an autolink is its URL.
    public static TheoryData<string, string[]> LinkTexts { get; } = new()
    {
        { "[plain text](a.md)", ["plain text"] },
        { "[a *b* **c**](a.md)", ["a b c"] },
        { "[`code` text](a.md)", ["code text"] },
        { "[a &amp; b](a.md)", ["a & b"] },
        { "[](a.md)", [string.Empty] },
        { "[ref text][r]\n\n[r]: a.md\n", ["ref text"] },
        { "[r][]\n\n[r]: a.md\n", ["r"] },
        { "[r]\n\n[r]: a.md\n", ["r"] },
        { "![alt text](i.png)", ["alt text"] },
        { "<https://example.org/a>", ["https://example.org/a"] },
        { "[one](a.md) and [two](b.md)", ["one", "two"] },
    };

    [Theory]
    [MemberData(nameof(LinkTexts))]
    public void Read_GivesThePlainTextOfEachLink(string text, IEnumerable<string> expected)
        => Assert.Equal(expected, Read(text).Links.Select(link => link.Text), StringComparer.Ordinal);

    // The text of a heading (slice 9): literals, code spans, link and emphasis text, entities and autolink URLs; the alt text of an image and
    // the HTML tags are no text.
    public static TheoryData<string, string> HeadingTexts { get; } = new()
    {
        { "# Plain *em* `code` [link](a.md) text", "Plain em code link text" },
        { "# before ![alt text](i.png) after", "before  after" },
        { "# ![alt text](i.png)", string.Empty },
        { "# caf&eacute; &amp; more", "caf\u00e9 & more" },
        { "# see <https://example.org/p> now", "see https://example.org/p now" },
        { "# a <b>bold</b> tag", "a bold tag" },
        { "# T <a id=\"x\"></a> after", "T  after" },
    };

    [Theory]
    [MemberData(nameof(HeadingTexts))]
    public void Read_GivesTheRenderedTextOfAHeading(string text, string expected)
        => Assert.Equal(expected, Assert.Single(Read(text + "\n").Headings).Text);

    // The `id` and `name` values of the `<a>` tags (slice 9), in the order of the document: the tags of an HTML block and of an HTML inline.
    public static TheoryData<string, string[]> HtmlAnchorTexts { get; } = new()
    {
        { "<a id=\"x\"></a>\n", ["x"] },
        { "<a name=\"y\"></a>\n", ["y"] },
        { "<a name='single'></a>\n", ["single"] },
        { "<A ID=\"Upper\"></A>\n", ["Upper"] },
        { "<a href=\"b.md\" id=\"later\">t</a>\n", ["later"] },
        { "text <a id=\"inline\">t</a> here\n", ["inline"] },
        { "# T <a id=\"inhead\"></a> after\n", ["inhead"] },
        { "<a id=\"first\"></a>\n\ntext <a name=\"second\">t</a>\n\n<a id=\"third\"></a>\n", ["first", "second", "third"] },
        { "<a href=\"b.md\">no anchor</a>\n", [] },
        { "<!-- <a id=\"c\"></a> -->\n", [] },
        { "text <!-- <a id=\"c\"> --> more\n", [] },
        { "<div>\n<!-->\n<a id=\"x\"></a>\n</div>\n", ["x"] },
        { "<div>\n<!--->\n<a id=\"x\"></a>\n</div>\n", ["x"] },
        { "<div>\n<!-- <a id=\"c\"> -->\n</div>\n", [] },
        { "<a data-id=\"x\"></a>\n", [] },
        { "<a aria-name=\"x\"></a>\n", [] },
        { "<div id=\"d\"></div>\n", [] },
        { "<abbr id=\"n\">t</abbr>\n", [] },
        { "`<a id=\"code\"></a>`\n", [] },
        { "```\n<a id=\"fenced\"></a>\n```\n", [] },
        { "plain text\n", [] },
    };

    // Many `<a ` without a `>` are read in bounded time (no quadratic scan for the end of each tag).
    [Fact]
    public void Read_ManyOpenAnchorTagsAreReadInBoundedTime()
    {
        string text = "para " + string.Concat(Enumerable.Repeat("<a ", 30_000)) + "\n";
        Stopwatch clock = Stopwatch.StartNew();

        MarkdownFacts facts = Read(text);

        clock.Stop();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "read took " + clock.Elapsed.ToString("c", CultureInfo.InvariantCulture));
        Assert.Empty(facts.HtmlAnchors);
    }

    [Theory]
    [MemberData(nameof(HtmlAnchorTexts))]
    public void Read_GivesTheIdAndNameOfTheAnchorTags(string text, IEnumerable<string> expected)
        => Assert.Equal(expected, Read(text).HtmlAnchors, StringComparer.Ordinal);

    [Fact]
    public void ReadImports_RefusesNull()
        => Assert.Throws<ArgumentNullException>(() => MarkdownReader.ReadImports(null!));

    [Fact]
    public void Read_RefusesNull()
        => Assert.Throws<ArgumentNullException>(() => MarkdownReader.Read(null!));
}
