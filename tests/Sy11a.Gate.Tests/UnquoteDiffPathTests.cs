using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Tests;

/// <summary>
/// <see cref="GitChanges.UnquoteDiffPath"/>: git's C-style quoting of a diff path decoded completely - the simple escapes, the
/// three-digit octal escapes as raw UTF-8 bytes, raw multi-byte characters between them - and the odd spellings that are not
/// a whole quoted path.
/// </summary>
public sealed class UnquoteDiffPathTests
{
    [Theory]
    [InlineData("\"a b.cs\"", "a b.cs")]
    [InlineData("\"\"", "")]
    [InlineData("\"src/日本.cs\"", "src/日本.cs")]
    public void AQuotedPathWithoutEscapes_IsItsInside(string quoted, string expected)
        => Assert.Equal(expected, GitChanges.UnquoteDiffPath(quoted));

    [Theory]
    [InlineData("\"a\\tb\"", "a\tb")]
    [InlineData("\"a\\nb\"", "a\nb")]
    [InlineData("\"a\\rb\"", "a\rb")]
    [InlineData("\"a\\ab\"", "a\ab")]
    [InlineData("\"a\\bb\"", "a\bb")]
    [InlineData("\"a\\fb\"", "a\fb")]
    [InlineData("\"a\\vb\"", "a\vb")]
    [InlineData("\"a\\\\b\"", "a\\b")]
    [InlineData("\"a\\\"b\"", "a\"b")]
    [InlineData("\"a\\qb\"", "aqb")]
    public void ASimpleEscape_IsItsCharacter(string quoted, string expected)
        => Assert.Equal(expected, GitChanges.UnquoteDiffPath(quoted));

    [Theory]
    [InlineData("\"\\303\\251.cs\"", "é.cs")]
    [InlineData("\"dir/\\346\\227\\245.cs\"", "dir/日.cs")]
    [InlineData("\"x\\101\"", "xA")]
    [InlineData("\"\\101\\102\"", "AB")]
    public void OctalEscapes_AreRawBytesDecodedAsUtf8(string quoted, string expected)
        => Assert.Equal(expected, GitChanges.UnquoteDiffPath(quoted));

    [Fact]
    public void EscapesAndRawMultiByteRuns_MixInOrder()
        => Assert.Equal("日 \t本\\é\"x", GitChanges.UnquoteDiffPath("\"日 \\t本\\\\\\303\\251\\\"x\""));

    [Theory]
    [InlineData("\"\\12\"", "12")]
    [InlineData("\"\\189\"", "189")]
    [InlineData("\"a\\1\"", "a1")]
    public void ABackslashBeforeFewerThanThreeOctalDigits_IsASimpleEscapeOfTheNextCharacter(string quoted, string expected)
        => Assert.Equal(expected, GitChanges.UnquoteDiffPath(quoted));

    [Theory]
    [InlineData("\"ab\\\"", "ab")]
    [InlineData("\"\\\"", "")]
    public void ABackslashRightBeforeTheClosingQuote_IsDropped(string quoted, string expected)
        => Assert.Equal(expected, GitChanges.UnquoteDiffPath(quoted));

    [Theory]
    [InlineData("plain.cs", "plain.cs")]
    [InlineData("\"", "")]
    [InlineData("\"unterminated.cs", "unterminated.cs")]
    [InlineData("\"\"x", "x")]
    [InlineData("x\"", "x\"")]
    [InlineData("", "")]
    public void AnythingButAWholeQuotedPath_LosesOnlyItsLeadingQuotes(string text, string expected)
        => Assert.Equal(expected, GitChanges.UnquoteDiffPath(text));
}
