using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The cut engine of the context pack (0005 R-002): cut from the end, no back-filling, headings that count, the header outside the budget.
/// Every heading below is <c>"## X\n"</c> (5 bytes, 2 tokens); an item of 7 characters plus its newline is 2 tokens, <c>"x"</c> plus its newline is 1.
/// </summary>
public sealed class PackRendererTests
{
    private const string Header = "<!-- header -->";

    [Fact]
    public void Render_WithoutABudgetWritesEverythingAndNoCutSection()
    {
        PackDocument document = new(Header, [Section("A", "- a-one", "- a-two"), Section("B", "- b-one")]);

        string text = PackRenderer.Render(document, budgetTokens: null);

        Assert.Equal(Header + "\n## A\n- a-one\n- a-two\n## B\n- b-one\n", text);
        Assert.DoesNotContain("## Cut", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_WithABudgetThatFitsEverythingWritesNoCutSection()
    {
        PackDocument document = new(Header, [Section("A", "- a-one", "- a-two")]);

        string text = PackRenderer.Render(document, budgetTokens: 6);

        Assert.Equal(Header + "\n## A\n- a-one\n- a-two\n", text);
    }

    [Fact]
    public void Render_CutsTheFirstItemThatDoesNotFitAndEveryLaterItemWithoutBackFilling()
    {
        // Heading A (2) + a1 (2) = 4 of 5; a2 (10 tokens) does not fit; a3 (1 token) would fit the one token left, b1 would fit a bigger budget.
        PackDocument document = new(
            Header,
            [
                Section("A", "- a-one", "- " + new string('x', 38), "x"),
                Section("B", "- b-one"),
            ]);

        string text = PackRenderer.Render(document, budgetTokens: 5);

        Assert.StartsWith(Header + "\n## A\n- a-one\n## Cut\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\nx\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## B", text, StringComparison.Ordinal);
        Assert.Contains("- A: 2 (", text, StringComparison.Ordinal);
        Assert.Contains("- B: 1 (b-one)\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_CutsEverythingAfterTheCutEvenWhenALaterItemIsSmall()
    {
        PackDocument document = new(
            Header,
            [
                Section("A", "- a-one"),
                Section("B", "- " + new string('y', 80)),
                Section("C", "z"),
            ]);

        string text = PackRenderer.Render(document, budgetTokens: 10);

        Assert.Equal(Header + "\n## A\n- a-one\n## Cut\n- B: 1 (" + new string('y', 80) + ")\n- C: 1 (z)\n", text);
    }

    [Fact]
    public void Render_WritesASectionHeadingOnlyWhenOneOfItsItemsIsKept()
    {
        PackDocument document = new(Header, [Section("A", "- a-one"), Section("B", "- b-one")]);

        // A costs 4, B would cost 4 more.
        string text = PackRenderer.Render(document, budgetTokens: 7);

        Assert.Contains("## A\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## B\n", text, StringComparison.Ordinal);
        Assert.Contains("- B: 1 (b-one)\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_CountsTheTokensOfTheHeading()
    {
        PackDocument document = new(Header, [Section("A", "- a-one")]);

        string fits = PackRenderer.Render(document, budgetTokens: 4);
        string tooSmall = PackRenderer.Render(document, budgetTokens: 3);

        Assert.Equal(Header + "\n## A\n- a-one\n", fits);
        Assert.Equal(Header + "\n## Cut\n- A: 1 (a-one)\n", tooSmall);
    }

    [Fact]
    public void Render_WritesTheHeaderEvenWithNoBudgetLeft()
    {
        string header = "<!-- " + new string('h', 400) + " -->";
        PackDocument document = new(header, [Section("A", "- a-one")]);

        string text = PackRenderer.Render(document, budgetTokens: 0);

        Assert.StartsWith(header + "\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## A", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_UsesNewlinesOnlyEndsWithExactlyOneAndLeavesNoTrailingSpaces()
    {
        PackDocument document = new(Header + "\n", [Section("A", "- a-one\n", "- a-two", "- a-three", "- a-four", "- a-five"), Section("B", "- b-one")]);

        string text = PackRenderer.Render(document, budgetTokens: 6);

        Assert.DoesNotContain('\r', text);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.False(text.EndsWith("\n\n", StringComparison.Ordinal), text);
        Assert.DoesNotContain(text.Split('\n'), line => line.EndsWith(' ', StringComparison.Ordinal) || line.EndsWith('\t', StringComparison.Ordinal));
        Assert.Contains("## Cut\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_ListsAtMostThreeNamesAndAnEllipsisWhenMoreWereCut()
    {
        PackDocument document = new(Header, [Section("A", "- n1", "- n2", "- n3", "- n4")]);

        string text = PackRenderer.Render(document, budgetTokens: 0);

        Assert.Equal(Header + "\n## Cut\n- A: 4 (n1, n2, n3, ...)\n", text);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 10)]
    [InlineData(2, 1)]
    [InlineData(2, 50)]
    [InlineData(3, 0)]
    [InlineData(3, 100)]
    [InlineData(4, 10)]
    [InlineData(4, 100)]
    [InlineData(5, 1)]
    [InlineData(5, 60)]
    [InlineData(6, 0)]
    [InlineData(6, 10)]
    [InlineData(6, 50)]
    [InlineData(6, 100)]
    public void Render_TheCutBlockHasOneLineAtMostPerSectionWithAtMostThreeNames(int sections, int budget)
    {
        const int ItemsPerSection = 50;
        PackDocument document = new(Header, [.. Enumerable.Range(1, sections).Select(s => ManyItems(s, ItemsPerSection))]);

        string text = PackRenderer.Render(document, budget);

        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int cutAt = Array.IndexOf(lines, "## Cut");
        string[] cutLines = cutAt < 0 ? [] : lines[(cutAt + 1)..];
        int kept = (cutAt < 0 ? lines : lines[..cutAt]).Count(line => line.StartsWith("- item-", StringComparison.Ordinal));

        Assert.True(cutLines.Length <= sections, text);
        Assert.All(cutLines, line => AssertCutLine(line, ItemsPerSection));
        Assert.Equal(sections * ItemsPerSection, kept + cutLines.Sum(line => CutLine.Parse(line).Count));
    }

    private static PackSection Section(string title, params string[] texts)
        => new(title, [.. texts.Select(text => new PackItem(text.TrimStart('-', ' ').TrimEnd('\n'), text))]);

    private static PackSection ManyItems(int section, int count)
    {
        string[] words = ["Zebra", "alpha", "Mid", "omega", "Beta"];
        return new PackSection(
            "Section" + Number(section),
            [.. Enumerable.Range(1, count).Select(i => new PackItem(
                words[i % words.Length] + "." + Number(section) + "." + Number(i),
                "- item-" + Number(section) + "-" + Number(i))),
            ]);
    }

    private static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void AssertCutLine(string line, int itemsPerSection)
    {
        CutLine cut = CutLine.Parse(line);

        Assert.StartsWith("Section", cut.Title, StringComparison.Ordinal);
        Assert.InRange(cut.Count, 1, itemsPerSection);
        Assert.True(cut.Names.Length <= 3, line);
        Assert.Equal(cut.Count > 3, cut.Ellipsis);
        Assert.Equal(Math.Min(cut.Count, 3), cut.Names.Length);
    }

    // `- <title>: <count> (<names>)`, the names joined by `, ` and `, ...` after them when more were cut.
    private sealed record CutLine(string Title, int Count, string[] Names, bool Ellipsis)
    {
        public static CutLine Parse(string line)
        {
            Assert.StartsWith("- ", line, StringComparison.Ordinal);
            Assert.EndsWith(")", line, StringComparison.Ordinal);
            int colon = line.IndexOf(": ", StringComparison.Ordinal);
            int open = line.IndexOf(" (", StringComparison.Ordinal);
            Assert.True(colon > 2 && open > colon, line);

            string names = line[(open + 2)..^1];
            bool ellipsis = names.EndsWith(", ...", StringComparison.Ordinal);
            if (ellipsis)
            {
                names = names[..^5];
            }

            return new CutLine(
                line[2..colon],
                int.Parse(line[(colon + 2)..open], System.Globalization.CultureInfo.InvariantCulture),
                names.Split(", "),
                ellipsis);
        }
    }
}
