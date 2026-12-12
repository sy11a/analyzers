using System.Globalization;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1369 review minor 2: the captured output of a build child is bounded (<see cref="BoundedOutputText"/>): output up to the
/// head and tail bounds together is kept whole and unchanged; past them the head, one marker line with the number of dropped
/// characters, and the tail - however the output arrived in chunks. The rows use small bounds through the internal
/// constructor; the defaults are 64 Ki and 1 Mi. On the base commit the output was one unbounded buffer and the type did not
/// exist.
/// </summary>
public sealed class BoundedOutputTextTests
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz0123";

    private static string Marker(long dropped)
        => string.Create(CultureInfo.InvariantCulture, $"{Environment.NewLine}[... {dropped} characters of the output dropped ...]{Environment.NewLine}");

    [Fact]
    public void TheDefaultBounds_AreA64KiHeadAndA1MiTail()
    {
        Assert.Equal(64 * 1024, BoundedOutputText.HeadChars);
        Assert.Equal(1024 * 1024, BoundedOutputText.TailChars);
    }

    [Fact]
    public void NoOutput_IsEmpty() => Assert.Equal(string.Empty, new BoundedOutputText(4, 8).ToString());

    // Up to head + tail characters, in one chunk or many: the text as written, with no marker.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(12)]
    public void OutputWithinTheBounds_IsUnchanged(int chunk)
    {
        string text = Alphabet[..12];

        Assert.Equal(text, Appended(new BoundedOutputText(4, 8), text, chunk));
    }

    [Fact]
    public void OutputShorterThanTheHead_IsUnchanged()
        => Assert.Equal("ab", Appended(new BoundedOutputText(4, 8), "ab", 1));

    // Past the bounds: the first 4, the marker naming the 18 dropped, the last 8 - whatever the chunks were.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(30)]
    public void OutputPastTheBounds_KeepsTheHeadAndTheTailAroundTheMarker(int chunk)
        => Assert.Equal("abcd" + Marker(18) + "wxyz0123", Appended(new BoundedOutputText(4, 8), Alphabet, chunk));

    // One character past the bounds drops exactly one.
    [Fact]
    public void OneCharacterPastTheBounds_DropsOne()
        => Assert.Equal("abcd" + Marker(1) + "fghijklm", Appended(new BoundedOutputText(4, 8), Alphabet[..13], 1));

    // A long run is trimmed as it goes: the count of dropped characters is the whole of what is not kept.
    [Fact]
    public void ALongRun_CountsEveryDroppedCharacter()
    {
        BoundedOutputText text = new(4, 8);
        for (int i = 0; i < 1000; i++)
        {
            text.Append("0123456789");
        }

        Assert.Equal("0123" + Marker(10_000 - 12) + "23456789", text.ToString());
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(4, 0)]
    [InlineData(-1, 8)]
    public void ABoundThatIsNotPositive_IsRefused(int head, int tail)
        => _ = Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedOutputText(head, tail));

    [Fact]
    public void ANullChunk_IsRefused()
        => _ = Assert.Throws<ArgumentNullException>(() => new BoundedOutputText(4, 8).Append(null!));

    private static string Appended(BoundedOutputText bounded, string text, int chunk)
    {
        for (int start = 0; start < text.Length; start += chunk)
        {
            bounded.Append(text.Substring(start, Math.Min(chunk, text.Length - start)));
        }

        return bounded.ToString();
    }
}
