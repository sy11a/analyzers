using System.Text;
using Sy11a.Opsec.Inputs;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The matcher of the protected fragments (case 0013 R-012): NFKC and upper-invariant on both sides, ordinal; the column of
/// a match only when the fold moved nothing; the raw bytes of a binary blob with ASCII case folding over the UTF-8 bytes and
/// the UTF-16LE/BE code units. Every fragment here is invented.
/// </summary>
public sealed class FragmentMatcherTests
{
    private static readonly ProtectedFragment _vendor = new("zzqvendor", 4);

    private static string Fold(string text) => text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    [Theory]
    [InlineData("zzqvendor")]
    [InlineData("ZZQVENDOR")]
    [InlineData("ZzQvEnDoR")]
    [InlineData("a zzqvendor b")]
    [InlineData("prefixzzqvendorsuffix")]
    [InlineData("ｚｚｑｖｅｎｄｏｒ")]
    [InlineData("ＺＺＱＶＥＮＤＯＲ")]
    [InlineData("zzqｖendor")]
    public void A_fragment_is_found_in_any_case_and_in_its_full_width_compatibility_form(string text)
        => Assert.True(FragmentMatcher.TextContains(text, _vendor));

    [Theory]
    [InlineData("")]
    [InlineData("zzq vendor")]
    [InlineData("zzqvendo")]
    [InlineData("zzq-vendor")]
    [InlineData("vendorzzq")]
    public void A_text_without_the_fragment_is_not_a_match(string text)
        => Assert.False(FragmentMatcher.TextContains(text, _vendor));

    [Fact]
    public void Contains_answers_the_index_in_the_folded_text()
    {
        bool found = FragmentMatcher.Contains(Fold("ab zzqvendor"), _vendor, out int index);

        Assert.True(found);
        Assert.Equal(3, index);
    }

    [Fact]
    public void A_fragment_whose_needle_folds_to_nothing_matches_nothing()
    {
        // A list line never folds to nothing (it is at least three characters), but the guard holds on its own.
        ProtectedFragment empty = new(string.Empty, 1);

        Assert.False(FragmentMatcher.Contains("ANY TEXT", empty, out _));
    }

    [Fact]
    public void The_column_of_a_plain_line_is_the_one_based_index_of_the_match()
    {
        const string line = "ab zzqvendor";
        string normalised = line.Normalize(NormalizationForm.FormKC);
        string folded = normalised.ToUpperInvariant();
        _ = FragmentMatcher.Contains(folded, _vendor, out int index);

        Assert.Equal(4, FragmentMatcher.ColumnOf(line, normalised, folded, index));
    }

    [Theory]
    // Full-width letters: NFKC changes the characters, so the index of the folded form names no character of the line.
    [InlineData("ab ｚｚｑvendor")]
    // A decomposed accent before the match: NFKC composes it and shifts every offset after it by one.
    [InlineData("e\u0301 zzqvendor")]
    // A ligature before the match: NFKC widens it to two characters.
    [InlineData("\uFB01 zzqvendor")]
    public void When_normalisation_moved_characters_the_honest_column_is_the_start_of_the_line(string line)
    {
        string normalised = line.Normalize(NormalizationForm.FormKC);
        string folded = normalised.ToUpperInvariant();
        Assert.True(FragmentMatcher.Contains(folded, _vendor, out int index));

        Assert.Equal(1, FragmentMatcher.ColumnOf(line, normalised, folded, index));
    }

    [Theory]
    [InlineData("zzqvendor")]
    [InlineData("ZZQVENDOR")]
    [InlineData("zZqVeNdOr")]
    public void The_bytes_of_a_binary_blob_match_the_utf8_fragment_with_ascii_case_folding(string spelling)
    {
        byte[] bytes = [0x00, 0x01, .. Encoding.ASCII.GetBytes(spelling), 0xFF, 0x00];

        Assert.True(FragmentMatcher.BytesContain(bytes, _vendor));
    }

    [Theory]
    [InlineData("zzqvendor")]
    [InlineData("ZZQVENDOR")]
    public void The_bytes_of_a_utf16_blob_match_its_little_and_big_endian_spellings(string spelling)
    {
        byte[] little = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(spelling)];
        byte[] big = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(spelling)];

        Assert.True(FragmentMatcher.BytesContain(little, _vendor));
        Assert.True(FragmentMatcher.BytesContain(big, _vendor));
    }

    [Fact]
    public void A_non_ascii_fragment_is_found_in_utf16_in_its_exact_upper_and_lower_spellings()
    {
        ProtectedFragment cafe = new("zzqcafé", 1);

        Assert.True(FragmentMatcher.BytesContain([0x00, .. Encoding.Unicode.GetBytes("ZZQCAFÉ")], cafe));
        Assert.True(FragmentMatcher.BytesContain([0x00, .. Encoding.BigEndianUnicode.GetBytes("zzqcafé")], cafe));
        Assert.True(FragmentMatcher.BytesContain([0x00, .. Encoding.UTF8.GetBytes("zzqcafé")], cafe));
    }

    [Theory]
    [InlineData("")]
    [InlineData("7A7A71")]
    [InlineData("007A7A7176656E646F00")]
    public void Bytes_without_the_whole_fragment_are_not_a_match(string hex)
        => Assert.False(FragmentMatcher.BytesContain(Convert.FromHexString(hex), _vendor));

    [Fact]
    public void The_ascii_fold_of_the_bytes_folds_letters_only()
    {
        // '@' (0x40) and '`' (0x60) sit next to the letter ranges: a fold that is off by one would make them equal to
        // 'A'-1 and 'a'-1 and match a fragment that holds neither.
        ProtectedFragment at = new("zz@q", 1);

        Assert.True(FragmentMatcher.BytesContain([0x00, .. "ZZ@Q"u8], at));
        Assert.False(FragmentMatcher.BytesContain([0x00, .. "zz`q"u8], at));
    }
}
