using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The shown form of an untrusted name or path (#1246 m2): a control character, an escape or a newline of a name never
/// reaches a problem line as itself, a byte that is not UTF-8 is named as \xHH, a backslash is doubled, a long name is
/// cut at the cap with a marker that names its length, and a path shown one name at a time is capped as a whole.
/// </summary>
public sealed class UntrustedTextTests
{
    [Fact]
    public void AnEscapeAndANewlineInAName_AreShownEscaped()
        => Assert.Equal("a\\u001B[31mred\\u000Ab", UntrustedText.ShowName("a\u001B[31mred\nb"u8));

    [Fact]
    public void AnEscapeAndANewlineInAText_AreShownEscaped()
        => Assert.Equal("/tmp/a\\u001B[2Jb\\u000D\\u000Ac", UntrustedText.Show("/tmp/a\u001B[2Jb\r\nc"));

    [Fact]
    public void ABackslashABacktickAndABidiOverride_AreShownEscapedAndCannotForgeAnEscape()
    {
        Assert.Equal("\\\\u000A\\u0060\\u202E", UntrustedText.Show("\\u000A`\u202E"));
        Assert.Equal("\\\\x41", UntrustedText.ShowName("\\x41"u8));
    }

    [Fact]
    public void ANameThatIsNotUtf8_IsShownByteByByte()
    {
        byte[] name = [(byte)'b', (byte)'a', (byte)'d', 0xFF, (byte)'-', 0xC3, (byte)'-', 0xE2, 0x82];

        Assert.Equal("bad\\xFF-\\xC3-\\xE2\\x82", UntrustedText.ShowName(name));
    }

    [Fact]
    public void ANameOfValidUtf8OutsideTheBmp_IsShownAsItself()
        => Assert.Equal("caf\u00E9-\U0001F600", UntrustedText.ShowName("caf\u00E9-\U0001F600"u8));

    [Fact]
    public void AFourKibibyteName_IsCutAtTheNameCapWithItsLength()
    {
        byte[] name = new byte[4096];
        Array.Fill(name, (byte)'n');

        Assert.Equal(new string('n', UntrustedText.NameCap) + " [cut: 4096 bytes]", UntrustedText.ShowName(name));
    }

    [Fact]
    public void ACutName_NeverEndsInHalfAnEscape()
    {
        byte[] name = new byte[200];
        Array.Fill(name, (byte)0x1B);

        // Each ESC is six characters (\u001B): 21 of them fill 126 of the 128, and the 22nd does not fit whole.
        Assert.Equal(string.Concat(Enumerable.Repeat("\\u001B", 21)) + " [cut: 200 bytes]", UntrustedText.ShowName(name));
    }

    [Fact]
    public void AFourKibibyteTextOfControls_IsCutAtTheTextCap()
    {
        string text = new('\n', 4096);

        // Each newline is six characters: 682 of them fill 4092 of the 4096.
        Assert.Equal(string.Concat(Enumerable.Repeat("\\u000A", 682)) + " [cut]", UntrustedText.Show(text));
    }

    [Fact]
    public void ATextAtTheCap_IsShownWhole()
    {
        string text = new('t', UntrustedText.TextCap);

        Assert.Equal(text, UntrustedText.Show(text));
    }

    [Fact]
    public void ANameJoinedToAShownPath_IsTheDirectoryASlashAndTheShownName()
        => Assert.Equal("/tmp/t/a\\u001Bb\\xFF", UntrustedText.JoinName("/tmp/t", [(byte)'a', 0x1B, (byte)'b', 0xFF]));

    [Fact]
    public void ANameThatWouldTakeTheShownPathPastTheTextCap_IsNotJoined()
    {
        string directory = new('d', UntrustedText.TextCap - 2);

        Assert.Equal(directory + "/a", UntrustedText.JoinName(directory, "a"u8));
        Assert.Null(UntrustedText.JoinName(directory, "ab"u8));
    }

    [Fact]
    public void AnEscapeThatWouldTakeTheShownPathPastTheTextCap_IsNotJoined()
    {
        // The name is one byte, its shown form six characters: the cap counts the shown form.
        string directory = new('d', UntrustedText.TextCap - 6);

        Assert.Null(UntrustedText.JoinName(directory, [0x1B]));
    }

    [Fact]
    public void ALoneSurrogate_IsShownEscaped()
        => Assert.Equal("a\\uD800b", UntrustedText.Show("a\uD800b"));
}
