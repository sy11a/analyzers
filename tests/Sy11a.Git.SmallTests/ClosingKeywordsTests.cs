using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// <c>ClosingKeywords.Find</c> (0010 R-065): the closing keywords of GitHub, in any case, and the references they name.
/// </summary>
public sealed class ClosingKeywordsTests
{
    [Theory]
    [InlineData("close")]
    [InlineData("closes")]
    [InlineData("closed")]
    [InlineData("fix")]
    [InlineData("fixes")]
    [InlineData("fixed")]
    [InlineData("resolve")]
    [InlineData("resolves")]
    [InlineData("resolved")]
    public void Every_keyword_is_found_in_any_case(string keyword)
    {
        foreach (string spelled in new[] { keyword, keyword.ToUpperInvariant(), char.ToUpperInvariant(keyword[0]) + keyword[1..] })
        {
            ClosingKeywords.ClosingReference reference = Assert.Single(ClosingKeywords.Find(spelled + " #12"));

            Assert.Equal(1, reference.Line);
            Assert.Equal(12, reference.Number);
            Assert.Null(reference.OwnerRepo);
            Assert.Equal(spelled + " #12", reference.Text);
        }
    }

    [Theory]
    [InlineData("fixes: #3")]
    [InlineData("Fixes:   #3")]
    [InlineData("fixes\t#3")]
    public void An_optional_colon_and_any_whitespace_may_follow_the_keyword(string text)
    {
        ClosingKeywords.ClosingReference reference = Assert.Single(ClosingKeywords.Find(text));

        Assert.Equal(3, reference.Number);
        Assert.Equal(text, reference.Text);
    }

    [Fact]
    public void An_owner_and_repository_before_the_number_are_kept()
    {
        ClosingKeywords.ClosingReference reference = Assert.Single(ClosingKeywords.Find("closes sy11a/sy11a_analyzers#105"));

        Assert.Equal("sy11a/sy11a_analyzers", reference.OwnerRepo);
        Assert.Equal(105, reference.Number);
    }

    [Fact]
    public void Each_keyword_on_a_line_makes_one_reference()
    {
        IReadOnlyList<ClosingKeywords.ClosingReference> references = ClosingKeywords.Find("fixes #1, fixes #2");

        Assert.Equal<int>([1, 2], references.Select(static reference => reference.Number));
    }

    [Fact]
    public void A_second_number_after_a_comma_without_a_keyword_is_not_a_reference()
    {
        ClosingKeywords.ClosingReference reference = Assert.Single(ClosingKeywords.Find("fixes #1, #2"));

        Assert.Equal(1, reference.Number);
    }

    [Fact]
    public void Lines_are_one_based_across_a_multi_line_text()
    {
        IReadOnlyList<ClosingKeywords.ClosingReference> references =
            ClosingKeywords.Find("What.\n\nfixes #4\nnothing\nCloses o/r#5\r\nresolved #6");

        Assert.Equal<int>([3, 5, 6], references.Select(static reference => reference.Line));
        Assert.Equal<int>([4, 5, 6], references.Select(static reference => reference.Number));
    }

    [Theory]
    [InlineData("prefix #1")]
    [InlineData("fixed-width #1")]
    [InlineData("fixes #12a")]
    [InlineData("fix#1")]
    [InlineData("fixes #99999999999")]
    [InlineData("see #5")]
    [InlineData("#5")]
    [InlineData("fixes the bug")]
    [InlineData("")]
    public void Text_that_is_not_a_closing_reference_gives_none(string text)
        => Assert.Empty(ClosingKeywords.Find(text));

    [Fact]
    public void A_number_beyond_the_int_range_is_skipped_and_the_next_reference_is_still_found()
    {
        ClosingKeywords.ClosingReference reference = Assert.Single(ClosingKeywords.Find("fixes #99999999999 and fixes #8"));

        Assert.Equal(8, reference.Number);
    }

    [Fact]
    public void A_reference_keeps_its_index_in_the_line_and_the_keyword_as_written()
    {
        IReadOnlyList<ClosingKeywords.ClosingReference> references = ClosingKeywords.Find("x\nab Fixes #1, fixes #2");

        Assert.Equal<int>([3, 13], references.Select(static reference => reference.Index));
        Assert.Equal("Fixes", references[0].Keyword);
        Assert.Equal("fixes", references[1].Keyword);
        Assert.All(references, static reference => Assert.Equal(2, reference.Line));
    }

    [Fact]
    public void A_null_text_is_refused()
        => _ = Assert.Throws<ArgumentNullException>(static () => ClosingKeywords.Find(null!));
}
