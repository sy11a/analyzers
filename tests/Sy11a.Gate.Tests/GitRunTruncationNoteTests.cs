using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The note behind the escaped stderr of a run (#1246 item 1): a cut by either cap carries one. The runner's cap of the
/// bytes (64 KiB) is named in bytes, as it always was; a cut by the cap of the escaped text alone (4 KiB of characters,
/// <see cref="GitStderrSanitiser"/>) - bytes the runner kept whole, whose escaped text ran past the cap - is named in
/// characters. A text that fits the cap carries no note at all.
/// </summary>
public sealed class GitRunTruncationNoteTests
{
    // The cap of the escaped text: 4 KiB of characters.
    private const int EscapedCap = 4 * 1024;

    private const string BytesNote = "\n[stderr truncated at 65536 bytes]";

    private const string CharactersNote = "\n[stderr truncated at 4096 characters]";

    private static BoundedGit.GitRun Run(string stderr, bool errorTruncated)
        => new(1, ReadOnlyMemory<byte>.Empty, Encoding.UTF8.GetBytes(stderr), errorTruncated);

    [Fact]
    public void ATextCutByTheEscapedCapAlone_CarriesTheCharactersNote()
    {
        BoundedGit.GitRun run = Run(new string('w', 5000), errorTruncated: false);

        Assert.Equal(new string('w', EscapedCap) + CharactersNote, run.SanitisedError);
    }

    [Fact]
    public void AnEscapeThatWouldEndPastTheCap_IsLeftOutAndTheCharactersNoteFollows()
    {
        // 4095 characters and a backtick: its escape is six characters, so it does not fit and the text is cut before it.
        BoundedGit.GitRun run = Run(new string('w', EscapedCap - 1) + "`", errorTruncated: false);

        Assert.Equal(new string('w', EscapedCap - 1) + CharactersNote, run.SanitisedError);
    }

    [Fact]
    public void ATextThatFillsTheCapExactly_CarriesNoNote()
    {
        BoundedGit.GitRun run = Run(new string('w', EscapedCap), errorTruncated: false);

        Assert.Equal(new string('w', EscapedCap), run.SanitisedError);
    }

    [Fact]
    public void AShortText_CarriesNoNote()
    {
        BoundedGit.GitRun run = Run("fatal: refused", errorTruncated: false);

        Assert.Equal("fatal: refused", run.SanitisedError);
        Assert.Equal(string.Empty, run.TruncationNote);
    }

    [Fact]
    public void ATextTheRunnerCut_CarriesTheBytesNoteAloneEvenWhenTheEscapedCapCutItToo()
    {
        BoundedGit.GitRun run = Run(new string('w', 5000), errorTruncated: true);

        Assert.Equal(new string('w', EscapedCap) + BytesNote, run.SanitisedError);
        Assert.Equal(BytesNote, run.TruncationNote);
    }

    [Fact]
    public void AShortTextTheRunnerCut_CarriesTheBytesNote()
    {
        BoundedGit.GitRun run = Run("fatal: refused", errorTruncated: true);

        Assert.Equal("fatal: refused" + BytesNote, run.SanitisedError);
    }

    [Theory]
    [InlineData(4096, 'w', false)]
    [InlineData(4097, 'w', true)]
    [InlineData(682, '`', false)]
    [InlineData(683, '`', true)]
    public void TheSanitiser_SaysWhetherItsCapCutTheText(int count, char character, bool expected)
    {
        string text = GitStderrSanitiser.Sanitise(Encoding.UTF8.GetBytes(new string(character, count)), out bool cut);

        Assert.Equal(expected, cut);
        Assert.True(text.Length <= EscapedCap, "the escaped text ran past its cap");
    }

    [Fact]
    public void TheUntrustedEscape_KeepsTheEndsOfTheText()
    {
        string text = BoundedGit.SanitiseUntrusted(Encoding.UTF8.GetBytes(" a blob 3\r"), out bool cut);

        Assert.Equal(@" a blob 3\u000D", text);
        Assert.False(cut);
    }
}
