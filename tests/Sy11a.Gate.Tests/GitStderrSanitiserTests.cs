using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The one sanitiser of a git's own stderr on its way into a report (N13 slice C, m6): the bytes are decoded as UTF-8 with a
/// replacement for a byte that is none, a byte order mark is dropped, the ends are trimmed, and every character that could
/// forge a line, an escape or an inline code span is written in its escaped form - a control character, a format character,
/// the line and paragraph separators and the backtick as <c>\uXXXX</c> (<c>\UXXXXXXXX</c> outside the BMP), a backslash
/// doubled, so a stderr that spells <c>\u000A</c> itself cannot pass for an escaped newline.
/// </summary>
public sealed class GitStderrSanitiserTests
{
    private static string Sanitise(string text) => GitStderrSanitiser.Sanitise(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData("fatal: plain words", "fatal: plain words")]
    [InlineData("a\u0001b", @"a\u0001b")]
    [InlineData("tab\there", @"tab\u0009here")]
    [InlineData("line\nforged", @"line\u000Aforged")]
    [InlineData("cr\rlf", @"cr\u000Dlf")]
    [InlineData("esc\u001B[31mred", @"esc\u001B[31mred")]
    [InlineData("del\u007F", @"del\u007F")]
    [InlineData("c1\u0085next", @"c1\u0085next")]
    [InlineData("a `code` span", @"a \u0060code\u0060 span")]
    [InlineData(@"back\slash", @"back\\slash")]
    [InlineData(@"spelled \u000A escape", @"spelled \\u000A escape")]
    [InlineData("sep\u2028para\u2029end", @"sep\u2028para\u2029end")]
    [InlineData("bidi\u202Eevil", @"bidi\u202Eevil")]
    [InlineData("zero\u200Bwidth", @"zero\u200Bwidth")]
    [InlineData("caf\u00E9 ok", "caf\u00E9 ok")]
    public void EveryCharacterThatCouldForgeIsEscapedAndTheRestStays(string stderr, string expected)
        => Assert.Equal(expected, Sanitise(stderr));

    [Fact]
    public void ATagCharacterOutsideTheBmpIsWrittenInItsEightDigitForm()
        => Assert.Equal(@"tag\U000E0001end", Sanitise("tag\U000E0001end"));

    [Fact]
    public void AnEmojiOutsideTheBmpStaysAsItself()
        => Assert.Equal("ok \U0001F600", Sanitise("ok \U0001F600"));

    [Fact]
    public void TheEndsAreTrimmedSoTheTrailingNewlineOfGitIsNoPartOfTheReport()
        => Assert.Equal("fatal: boom", Sanitise("  fatal: boom\n"));

    [Fact]
    public void ALeadingByteOrderMarkIsDropped()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, (byte)'o', (byte)'k'];

        Assert.Equal("ok", GitStderrSanitiser.Sanitise(bytes));
    }

    [Fact]
    public void AByteOrderMarkInsideTheTextIsAFormatCharacterAndEscaped()
    {
        byte[] bytes = [(byte)'a', 0xEF, 0xBB, 0xBF, (byte)'b'];

        Assert.Equal(@"a\uFEFFb", GitStderrSanitiser.Sanitise(bytes));
    }

    [Fact]
    public void AByteThatIsNoUtf8IsAReplacementNeverARefusal()
    {
        byte[] bytes = [(byte)'a', 0xFF, (byte)'b'];

        Assert.Equal("a\uFFFDb", GitStderrSanitiser.Sanitise(bytes));
    }

    [Fact]
    public void NoBytesAreTheEmptyText()
        => Assert.Equal(string.Empty, GitStderrSanitiser.Sanitise([]));

    [Fact]
    public void TwoBytesOfAByteOrderMarkAloneAreNoByteOrderMark()
    {
        byte[] bytes = [0xEF, 0xBB];

        Assert.Equal("\uFFFD", GitStderrSanitiser.Sanitise(bytes));
    }

    // ---- the escaped text is capped at 4 KiB of characters, cut at the end of an escape or a rune (m4)

    private const int Cap = 4 * 1024;

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    [Fact]
    public void ATextThatEscapesPastTheCapIsCutToTheCap()
    {
        string escaped = Sanitise(Repeat("a\u0001", 1000));

        // Seven characters a pair escaped: 585 pairs are 4095 characters, the next a fills the cap, its escape is left out.
        Assert.Equal(Cap, escaped.Length);
        Assert.Equal(Repeat(@"a\u0001", 585) + "a", escaped);
    }

    [Fact]
    public void BackticksPastTheCapAreCutAtTheEndOfAWholeEscape()
        => Assert.Equal(Repeat(@"\u0060", Cap / 6), Sanitise(Repeat("`", 1000)));

    [Theory]
    [InlineData("`", 6)]
    [InlineData("\u0001", 6)]
    [InlineData("\n", 6)]
    [InlineData("\u202E", 6)]
    [InlineData("\\", 2)]
    [InlineData("\U000E0001", 10)]
    public void AnEscapeThatWouldEndPastTheCapIsLeftOutWhole(string character, int escapedLength)
    {
        // The escape starts one character before the cap, so it would end past it: the text ends before the escape, and
        // nothing behind it is written either.
        string escaped = Sanitise(Repeat("a", Cap - escapedLength + 1) + character + "tail");

        Assert.Equal(Repeat("a", Cap - escapedLength + 1), escaped);
    }

    [Theory]
    [InlineData("`", 6)]
    [InlineData("\\", 2)]
    [InlineData("\U000E0001", 10)]
    [InlineData("\U0001F600", 2)]
    public void AnEscapeOrARuneThatEndsAtTheCapIsKeptWhole(string character, int escapedLength)
    {
        string escaped = Sanitise(Repeat("a", Cap - escapedLength) + character + "tail");

        Assert.Equal(Cap, escaped.Length);
        Assert.StartsWith(Repeat("a", Cap - escapedLength), escaped, StringComparison.Ordinal);
        Assert.DoesNotContain("tail", escaped, StringComparison.Ordinal);
    }

    [Fact]
    public void ASurrogatePairAcrossTheCapIsLeftOutWholeNeverHalved()
    {
        string escaped = Sanitise(Repeat("a", Cap - 1) + "\U0001F600tail");

        Assert.Equal(Repeat("a", Cap - 1), escaped);
        Assert.False(char.IsSurrogate(escaped[^1]), "the text ends in half a surrogate pair");
    }

    [Fact]
    public void AstralCharactersPastTheCapEndOnAWholePair()
    {
        // Two characters per emoji: an odd start puts every pair across an even cap.
        string escaped = Sanitise("a" + Repeat("\U0001F600", Cap));

        Assert.Equal(Cap - 1, escaped.Length);
        Assert.True(char.IsLowSurrogate(escaped[^1]), "the text does not end on the second half of a pair");
        Assert.True(char.IsHighSurrogate(escaped[^2]), "the text does not end on a whole pair");
    }

    [Fact]
    public void ATextThatEscapesToTheCapExactlyIsUnchangedAndCarriesNoNote()
    {
        string text = Repeat("a", Cap - 6) + "`";

        string escaped = Sanitise(text);

        Assert.Equal(Repeat("a", Cap - 6) + @"\u0060", escaped);
        Assert.DoesNotContain("truncated", escaped, StringComparison.Ordinal);
    }

    [Fact]
    public void ATextUnderTheCapIsUnchangedAndCarriesNoNote()
    {
        string text = Repeat("fatal: words ", 100);

        Assert.Equal(text.Trim(), Sanitise(text));
    }
    // The untrusted escape caps the bytes before it decodes them (#1246): a megabyte of untrusted text is cut, and the
    // escaped text stays within its cap. Passes on 52bed11c too (the base decoded every byte, then capped the text); the
    // row pins the result the byte cap must keep.
    [Fact]
    public void AMegabyteOfUntrustedTextIsCutToTheCap()
    {
        byte[] text = new byte[1024 * 1024];
        Array.Fill(text, (byte)'x');

        string escaped = GitStderrSanitiser.EscapeUntrusted(text, out bool cut);

        Assert.True(cut);
        Assert.True(escaped.Length <= Cap, "the escaped text is longer than its cap");
        Assert.Equal(new string('x', Cap), escaped);
    }

    // The byte cap falls inside a sequence: a byte order mark and three-byte characters put the lead byte of a
    // character at the last byte the cap keeps. The split sequence decodes as a replacement that the cap of the escaped text cuts.
    // Passes on 52bed11c too (the base decoded the whole input, where the sequence is whole); the row pins that the cut
    // never shows a U+FFFD.
    [Fact]
    public void AByteCapInsideAMultiByteSequenceShowsNoReplacementCharacter()
    {
        const int characters = Cap + 10;
        byte[] euro = Encoding.UTF8.GetBytes("\u20AC");
        List<byte> bytes = [0xEF, 0xBB, 0xBF];
        for (int i = 0; i < characters; i++)
        {
            bytes.AddRange(euro);
        }

        // The byte cap is three bytes per character of the text's cap and a sequence's worth more (UntrustedByteCap).
        Assert.Equal(euro[0], bytes[(3 * Cap) + 4 - 1]);

        string escaped = GitStderrSanitiser.EscapeUntrusted(bytes.ToArray(), out bool cut);

        Assert.True(cut);
        Assert.DoesNotContain('\uFFFD', escaped);
        Assert.Equal(new string('\u20AC', Cap), escaped);
    }
}
