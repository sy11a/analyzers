using Markdig;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

/// <summary>
/// A note and a skipped large project are text of the repository in a bullet of the mutate report (#792): each item
/// stays one tight list item, whatever block or inline markup it holds.
/// </summary>
public sealed class MutateMarkdownReportHostileTextTests
{
    private const string NotesHeading = "<h3>Notes</h3>";
    private const string SkippedHeading = "<h3>Skipped large test projects</h3>";

    private static readonly string[] _items =
    [
        "a\n\n  x\n# fake",
        "# h",
        "- x",
        "1. x",
        "```",
        "<b>x</b>",
        "[l](http://e)",
        string.Empty,
        "\n \n",
    ];

    // A pipeline close to what a forge renders.
    private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseAutoLinks()
        .UseTaskLists()
        .Build();

    private static readonly SurvivorCounts _counts = new(SurvivedMutants: 0, SurvivedLines: 0, DroppedByCap: 0, NoFastTest: 0);

    public static TheoryData<bool, string> SectionAndItem()
    {
        TheoryData<bool, string> data = [];
        foreach (bool notes in new[] { true, false })
        {
            foreach (string item in _items)
            {
                data.Add(notes, item);
            }
        }

        return data;
    }

    // The HTML of one section: the report holds only this section's list, and it is the last block of the report.
    private static string SectionHtml(bool notes, IReadOnlyList<string> items)
    {
        string markdown = MutateMarkdownReport.Render(
            MutationFixtures.Head, baseSha: null, baseRef: null, [], _counts, [], [],
            notes ? items : [],
            notes ? [] : items);
        string html = Markdown.ToHtml(markdown, _pipeline);
        string heading = notes ? NotesHeading : SkippedHeading;
        int at = html.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(at >= 0, html);
        return html[(at + heading.Length)..];
    }

    private static int CountOf(string text, string part)
        => (text.Length - text.Replace(part, string.Empty, StringComparison.Ordinal).Length) / part.Length;

    private static void AssertTightBullets(string section, int items)
    {
        Assert.Equal(items, CountOf(section, "<li>"));
        Assert.Equal(1, CountOf(section, "<ul>"));
        foreach (string tag in new[] { "<ol", "<h1", "<h2", "<h3", "<h4", "<h5", "<h6", "<pre", "<blockquote", "<p>", "<b>", "<a " })
        {
            Assert.DoesNotContain(tag, section, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(SectionAndItem))]
    public void An_item_renders_as_one_tight_list_item_that_starts_no_block(bool notes, string item)
        => AssertTightBullets(SectionHtml(notes, [item]), items: 1);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void All_hostile_items_together_render_as_one_tight_list_item_each(bool notes)
        => AssertTightBullets(SectionHtml(notes, _items), _items.Length);
}
