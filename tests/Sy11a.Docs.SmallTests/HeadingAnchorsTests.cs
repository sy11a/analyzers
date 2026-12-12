using Sy11a.Docs.Markdown;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The anchors of a Markdown document (case 0009 R-031, the clarification session 2026-10-26, slice 9): the slug of each heading as GitHub
/// names it, the numbers behind the slugs of equal headings, and the <c>id</c> and <c>name</c> of the <c>&lt;a&gt;</c> tags.
/// </summary>
public sealed class HeadingAnchorsTests
{
    private static MarkdownFacts Read(string text) => MarkdownReader.Read(FrontmatterSplitter.Split(text));

    // The documents and the ids GitHub renders for them. The ids were taken from the GitHub Markdown API on 2026-10-26
    // (`gh api markdown -f text=<document>`): the value of each `id="user-content-<id>"` of the HTML, and of each `name="user-content-<id>"`
    // of an `<a name>` tag, without the prefix. The set of ids is compared, not the order.
    public static TheoryData<string, string[]> Rendered { get; } = new()
    {
        { "# Plain words here\n", ["plain-words-here"] },
        { "# Hello, World: a? b! (c) it's \"q\" a/b R&D\n", ["hello-world-a-b-c-its-q-ab-rd"] },
        { "# a-b_c 123 x2y\n", ["a-b_c-123-x2y"] },
        { "# Two  spaces  here\n", ["two--spaces--here"] },
        { "# Dots.and.more\n", ["dotsandmore"] },
        { "# C++ and C#\n", ["c-and-c"] },
        { "# 50% off $5 @home ~tilde ^ caret = plus + pipe |\n", ["50-off-5-home-tilde--caret--plus--pipe-"] },
        { "# a \u2013 b \u2014 c\n", ["a--b--c"] },
        { "# Caf\u00e9 \u00dcnic\u00f6de \u00dcBER\n", ["caf\u00e9-\u00fcnic\u00f6de-\u00fcber"] },
        { "# \u65e5\u672c\u8a9e \u898b\u51fa\u3057\n", ["\u65e5\u672c\u8a9e-\u898b\u51fa\u3057"] },
        { "# \u00df\n", ["\u00df"] },
        { "# \u0130stanbul\n", ["i\u0307stanbul"] },
        { "# \uff21\uff42\uff43 fullwidth\n", ["\uff41\uff42\uff43-fullwidth"] },
        { "# \u01c5 title \u03a3\n", ["\u01c6-title-\u03c3"] },
        { "# x \u00b9 \u00b2 \u00bd\n", ["x---"] },
        { "# \u00b7mid dot\n", ["mid-dot"] },
        { "# \u00dcn\u00ef \u00a9\n", ["\u00fcn\u00ef-"] },
        { "# \U0001f600 leading\n", ["-leading"] },
        { "# mid \U0001f600 dle\n", ["mid--dle"] },
        { "# trailing \U0001f600\n", ["trailing-"] },
        { "# \u65e5\u672c \U0001f600\n", ["\u65e5\u672c-"] },
        { "# `code span` here\n", ["code-span-here"] },
        { "# *emph* and **strong** text\n", ["emph-and-strong-text"] },
        { "# __under__ x\n", ["under-x"] },
        { "# [link text](http://x.y) tail\n", ["link-text-tail"] },
        { "# caf&eacute; &amp; more\n", ["caf\u00e9--more"] },
        { "# ![alt text](a.png) after\n", ["-after"] },
        { "# <b>bold</b> html tag\n", ["bold-html-tag"] },
        { "# <https://example.com/p> auto\n", ["httpsexamplecomp-auto"] },
        { "# a\\*b\n", ["ab"] },
        { "# \U0001f600\n", [] },
        { "# !?\n", [] },
        { "# a\n\n# a\n\n# a\n", ["a", "a-1", "a-2"] },
        { "# a\n\n# a\n\n# a-1\n", ["a", "a-1", "a-1-1"] },
        { "# a-1\n\n# a\n\n# a\n", ["a-1", "a", "a-2"] },
        { "# a\n\n# a\n\n# a\n\n# a-2\n", ["a", "a-1", "a-2", "a-2-1"] },
        { "# A\n\n# a\n", ["a", "a-1"] },
        { "Setext over\ntwo lines\n===========\n\nSub head\n---\n", ["setext-overtwo-lines", "sub-head"] },
        { "# \U0001f600\n\n# \U0001f600\n\n# !?\n\n# ok\n", ["-1", "-2", "ok"] },
        { "<a id=\"x\"></a>\n\ntext <a id=\"z\">inline</a> here\n\n# H\n", ["x", "z", "h"] },
        { "<a name=\"y\"></a>\n\n# H\n", ["y", "h"] },
        { "# T <a id=\"inh\"></a> after\n", ["inh", "t--after"] },
        { "# Sub\n\n<a id=\"sub\"></a>\n", ["sub"] },
        // A comment holds no anchor: GitHub mints no id for a tag inside a comment, and a comment takes no id away from the text
        // around it. These values were reasoned out (CommonMark 0.31: a comment ends at the first `-->`), not taken from the API.
        { "<!---->\n", [] },
        { "<!-- a -- b <a id> -->\n", [] },
        { "# H\n<!-- c -->\n", ["h"] },
        { "<!-- c -->\n<a id=\"x\"></a>\n", ["x"] },
    };

    [Theory]
    [MemberData(nameof(Rendered))]
    public void Of_GivesTheIdsGitHubRendersForTheDocument(string markdown, IEnumerable<string> ids)
        => Assert.Equal(ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), HeadingAnchors.Of(Read(markdown)).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("Hello World", "hello-world")]
    [InlineData("A  B", "a--b")]
    [InlineData("Sub_Title-2", "sub_title-2")]
    [InlineData("What? (really)", "what-really")]
    [InlineData("", "")]
    public void Slug_LowerCasesKeepsWordsAndTurnsEachSpaceIntoADash(string text, string expected)
        => Assert.Equal(expected, HeadingAnchors.Slug(text));

    // The plan lower-cases the fragment of a link before it compares it, so the anchors of the `<a>` tags are lower-cased too.
    [Fact]
    public void Of_LowerCasesTheValueOfAnATag()
        => Assert.Equal(["mixed-case"], HeadingAnchors.Of(Read("<a id=\"Mixed-Case\"></a>\n")), StringComparer.Ordinal);

    [Fact]
    public void Of_ADocumentWithoutHeadingsOrTagsHasNoAnchors()
        => Assert.Empty(HeadingAnchors.Of(Read("Just text and [a link](a.md).\n")));

    [Fact]
    public void Slug_RefusesNull()
        => Assert.Throws<ArgumentNullException>(() => HeadingAnchors.Slug(null!));

    [Fact]
    public void Of_RefusesNull()
        => Assert.Throws<ArgumentNullException>(() => HeadingAnchors.Of(null!));
}
