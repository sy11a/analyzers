using Sy11a.Opsec.Inputs;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The mask of shown text (case 0013 R-004, R-013): every span a fragment matches becomes <c>***</c>; a match the fold cannot
/// map one-to-one onto the text (the normalisation moved characters) masks the whole text; and whatever leaves the mask
/// never holds the fragment under the matcher's own fold.
/// </summary>
public sealed class FragmentMaskTests
{
    private static readonly ProtectedFragment _vendor = new("zzqvendor", 1);

    private static readonly ProtectedFragment _street = new("zzqstraße", 2);

    [Theory]
    [InlineData("docs/zzqvendor.md", "docs/***.md")]
    [InlineData("zzqvendor", "***")]
    [InlineData("ZZQVendor/zzqVENDOR.txt", "***/***.txt")]
    [InlineData("a-zzqvendorzzqvendor-b", "a-******-b")]
    [InlineData("nothing to hide", "nothing to hide")]
    [InlineData("", "")]
    public void Every_spelled_span_is_masked_in_place(string text, string expected)
        => Assert.Equal(expected, FragmentMatcher.Mask(text, _vendor));

    [Theory]
    // Full-width letters fold to the fragment but are not its spelling: no span maps, the whole text goes.
    [InlineData("docs/ｚｚｑｖｅｎｄｏｒ.md")]
    [InlineData("ＺＺＱＶＥＮＤＯＲ")]
    // A spelled span is masked first, and the full-width one left behind still sends the whole text.
    [InlineData("zzqvendor and ｚｚｑｖｅｎｄｏｒ")]
    // A ligature in front of a full-width match: the fold is longer than the text.
    [InlineData("\uFB01 ｚｚｑvendor")]
    public void A_match_the_fold_cannot_locate_one_to_one_masks_the_whole_text(string text)
        => Assert.Equal("***", FragmentMatcher.Mask(text, _vendor));

    [Fact]
    public void A_ligature_in_front_of_a_spelled_match_keeps_the_rest_of_the_text()
        => Assert.Equal("\uFB01 ***", FragmentMatcher.Mask("\uFB01 zzqvendor", _vendor));

    [Theory]
    [InlineData("zzqstraße", "***")]
    [InlineData("ZZQSTRAßE", "***")]
    [InlineData("at zzqStraße 1", "at *** 1")]
    public void A_fragment_with_a_sharp_s_is_masked_in_every_spelling_the_fold_matches(string text, string expected)
        => Assert.Equal(expected, FragmentMatcher.Mask(text, _street));

    [Fact]
    public void A_fragment_that_is_the_mask_itself_ends_the_mask_instead_of_looping()
    {
        ProtectedFragment stars = new("***", 1);

        Assert.Equal("a *** b", FragmentMatcher.Mask("a *** b", stars));
    }

    public static TheoryData<string, string> Hostile { get; } = new()
    {
        { "zzqvendor", "zzqvendor" },
        { "x ZZQVENDOR y zzqvendor", "zzqvendor" },
        { "ｚｚｑｖｅｎｄｏｒ", "zzqvendor" },
        { "e\u0301zzqvendor and ｚｚｑｖendor", "zzqvendor" },
        { "\uFB01\uFB01 zzqvendor ｚｚｑvendor", "zzqvendor" },
        { "zzqstraße / ZZQSTRA\u1E9EE / ZZQSTRASSE / ｚｚｑstraße", "zzqstraße" },
        { "zzqzzqvendorvendor", "zzqvendor" },
        { "ZZQ\u0130VENDOR zzqivendor", "zzqivendor" },
        { "\u212Azzq zzqkzzq", "kzzq" },
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public void Nothing_that_leaves_the_mask_folds_to_the_fragment(string text, string fragmentText)
    {
        ProtectedFragment fragment = new(fragmentText, 1);
        Assert.True(FragmentMatcher.TextContains(text, fragment), "the row must hold the fragment to say anything");

        string masked = FragmentMatcher.Mask(text, fragment);

        Assert.False(FragmentMatcher.TextContains(masked, fragment), masked);
        Assert.DoesNotContain(fragmentText, masked, StringComparison.OrdinalIgnoreCase);
    }
}
