using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// <see cref="UntrustedSpellingNote.For"/>: the SY-NOPOLICY and SY-TIERLIST findings append the raw path that was refused and why (#841).
/// </summary>
public sealed class UntrustedSpellingNoteTests
{
    private const string BackslashReason = "contains '\\', which is not a path separator on this platform";
    private const string SegmentReason = "contains a '.' or '..' segment";

    // #1221: the note doubles every backslash of the path it names.
    private static string Doubled(string path) => path.Replace("\\", "\\\\", StringComparison.Ordinal);

    [Fact]
    public void OnUnix_ABackslashSpelledFileName_MatchesAfterTheLastBackslash()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        const string path = "/home/u/.nuget/packages\\id\\1.0\\analyzers\\dotnet\\cs\\X.dll";

        Assert.Equal($"; {Doubled(path)} {BackslashReason}", UntrustedSpellingNote.For([path], "X.dll"));
    }

    [Fact]
    public void OnUnix_AMixedSeparatorPath_MatchesTheNameAfterTheLastOfEither()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        const string path = "/home/u/.nuget/packages\\id\\1.0/analyzers/dotnet/cs/X.dll";

        Assert.Equal($"; {Doubled(path)} {BackslashReason}", UntrustedSpellingNote.For([path], "x.dll"));
    }

    [Fact]
    public void ADotDotPath_NamesTheSegmentReason()
    {
        const string path = "/pkgs/id/../id/1.0/analyzers/X.dll";

        Assert.Equal($"; {path} {SegmentReason}", UntrustedSpellingNote.For([path], "X.dll"));
    }

    [Fact]
    public void APathWithAnotherFileName_IsSkipped() =>
        Assert.Equal(string.Empty, UntrustedSpellingNote.For(["/pkgs/../Y.dll"], "X.dll"));

    [Fact]
    public void ANullFileName_ConsidersEveryPathAndReportsTheFirstUntrustedOne()
    {
        const string path = "/pkgs/../Y.dll";

        Assert.Equal($"; {path} {SegmentReason}", UntrustedSpellingNote.For(["/pkgs/ok/X.dll", path, "/pkgs/./Z.dll"], fileName: null));
    }

    [Fact]
    public void CleanPathsOrNoPaths_GiveNoNote()
    {
        Assert.Equal(string.Empty, UntrustedSpellingNote.For(["/pkgs/id/1.0/X.dll"], "X.dll"));
        Assert.Equal(string.Empty, UntrustedSpellingNote.For([], "X.dll"));
    }

    // #1051: an analyzer path is attacker-controlled; a line break, another control or format character and a backtick are
    // written out as \uXXXX in the note.
    [Theory]
    [InlineData("a\nb", "a\\u000Ab")]
    [InlineData("a\rb", "a\\u000Db")]
    [InlineData("a`b", "a\\u0060b")]
    [InlineData("a\u2028b", "a\\u2028b")]
    [InlineData("a\u202Eb", "a\\u202Eb")]
    [InlineData("a\0b", "a\\u0000b")]
    [InlineData("a\uDB40\uDC41b", "a\\U000E0041b")]
    [InlineData("a\uDB40\uDC7Fb", "a\\U000E007Fb")]
    public void Neutralise_WritesControlFormatAndBacktickCharactersOut(string text, string expected)
        => Assert.Equal(expected, UntrustedSpellingNote.Neutralise(text));

    // #1221: a lone surrogate is no character a renderer could show; it is written out like a control character. Built from
    // char values, so no theory data has to carry an invalid UTF-16 string.
    [Fact]
    public void Neutralise_WritesALoneSurrogateOut()
    {
        string high = "a" + new string((char)0xD800, 1) + "b";
        string low = "a" + new string((char)0xDC41, 1) + "b";

        Assert.Equal(["a\\uD800b", "a\\uDC41b"], [UntrustedSpellingNote.Neutralise(high), UntrustedSpellingNote.Neutralise(low)]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/pkgs/id/1.0/analyzers/dotnet/cs/X.dll")]
    [InlineData("/pkgs/id/X.dll <a> (b)")]
    [InlineData("smile \U0001F600")]
    [InlineData("caf\u00E9 \u4E2D")]
    public void Neutralise_LeavesAPlainPathAsItIs(string text)
        => Assert.Equal(text, UntrustedSpellingNote.Neutralise(text));

    // #1221: a backslash is doubled, so a path that spells an escape itself cannot pass for an escaped character.
    [Theory]
    [InlineData("a\\u000Ab", "a\\\\u000Ab")]
    [InlineData("a\\b", "a\\\\b")]
    [InlineData("a\\\nb", "a\\\\\\u000Ab")]
    public void Neutralise_DoublesABackslash(string text, string expected)
        => Assert.Equal(expected, UntrustedSpellingNote.Neutralise(text));

    [Fact]
    public void For_NeutralisesTheNamedPath()
    {
        const string path = "/pkgs/../a\nb`c/X.dll";

        Assert.Equal($"; /pkgs/../a\\u000Ab\\u0060c/X.dll {SegmentReason}", UntrustedSpellingNote.For([path], "X.dll"));
    }
}
