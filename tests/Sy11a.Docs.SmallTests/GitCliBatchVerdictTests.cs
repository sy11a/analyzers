using System.Globalization;
using System.Text;
using Sy11a.Docs.Repository;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// What the read of a batch refuses (#1246 items 4 and 6), read from crafted bytes instead of a git process: an answer that is
/// not the blob of the size its size check named - an object that changed between the two calls, or a git that lies - and a
/// byte after the last answer are refused as typed failures of the client, never read as data; and the header of an answer
/// in no known form is shown in a failure capped and escaped, the way a git's stderr is, so the repository's text cannot
/// flood a message or forge a line of it.
/// </summary>
public sealed class GitCliBatchVerdictTests
{
    private const string Id = "0123456789abcdef0123456789abcdef01234567";

    private static readonly string[] _batch = ["cat-file", "--batch"];

    private static readonly string[] _check = ["cat-file", "--batch-check"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static List<string> Read(string stdout, long size, Func<byte[], string>? decode = null)
        => GitCli.ReadBatchAnswers(Encoding.Latin1.GetBytes(stdout), [Id], [size], decode ?? (bytes => Encoding.UTF8.GetString(bytes)), _batch, Token);

    private static GitCliException Fail(string stdout, long size, Func<byte[], string>? decode = null)
        => Assert.Throws<GitCliException>(() => Read(stdout, size, decode));

    // A failure of the client's own making: no exit code, no stderr, no breach kind of the runner.
    private static void AssertOwnFailure(GitCliException exception)
    {
        Assert.Equal(GitReadBreachKind.None, exception.Kind);
        Assert.Null(exception.ExitCode);
        Assert.Equal(string.Empty, exception.StandardError);
    }

    // ---- the answer is the blob its size check named

    [Theory]
    [InlineData(Id + " blob 3\nfoo\n", 2L)]
    [InlineData(Id + " blob 2\nhi\n", 3L)]
    [InlineData(Id + " blob 0\n\n", 1L)]
    public void ABlobOfAnotherSizeThanItsCheckNamed_IsRefused(string stdout, long checkedSize)
    {
        GitCliException exception = Fail(stdout, checkedSize);

        AssertOwnFailure(exception);
        Assert.Contains("'" + Id + "' is not the blob of " + checkedSize.ToString(CultureInfo.InvariantCulture) + " bytes its size check named", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tree")]
    [InlineData("commit")]
    [InlineData("tag")]
    public void AnObjectThatIsNoLongerABlob_IsRefused(string type)
    {
        GitCliException exception = Fail(Id + " " + type + " 3\nfoo\n", 3);

        AssertOwnFailure(exception);
        Assert.Contains("is not the blob of 3 bytes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAnswerThatIsRefused_IsNeverHandedToTheDecode()
    {
        int decoded = 0;

        _ = Fail(Id + " blob 3\nfoo\n", 2, bytes =>
        {
            decoded++;
            return Encoding.UTF8.GetString(bytes);
        });

        Assert.Equal(0, decoded);
    }

    [Fact]
    public void ABlobOfTheSizeItsCheckNamed_IsRead()
        => Assert.Equal(["foo"], Read(Id + " blob 3\nfoo\n", 3));

    // ---- nothing after the last answer

    [Theory]
    [InlineData("x")]
    [InlineData("\n")]
    [InlineData(Id + " blob 3\nfoo\n")]
    public void ABatchOutputWithBytesAfterTheLastAnswer_IsRefused(string trailing)
    {
        GitCliException exception = Fail(Id + " blob 3\nfoo\n" + trailing, 3);

        AssertOwnFailure(exception);
        Assert.EndsWith("held bytes after the last answer, which no id asked for.", exception.Message, StringComparison.Ordinal);
    }

    // ---- a header in no known form is shown capped and escaped

    [Fact]
    public void AHeaderInNoKnownFormOfTheBatch_IsShownEscaped()
    {
        GitCliException exception = Fail(Id + " blob 3\u001B[2J\u0007`x`\r\nfoo\n", 3);

        AssertOwnFailure(exception);
        Assert.EndsWith(
            "in no known form: " + Id + @" blob 3\u001B[2J\u0007\u0060x\u0060\u000D.", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001B', exception.Message);
        Assert.DoesNotContain('\r', exception.Message);
    }

    [Fact]
    public void ALongHeaderOfTheBatch_IsShownCutWithANote()
    {
        GitCliException exception = Fail(Id + " blob x" + new string('z', 100_000) + "\n", 3);

        AssertOwnFailure(exception);
        Assert.Contains(" [header cut at 200 bytes].", exception.Message, StringComparison.Ordinal);
        Assert.True(exception.Message.Length < 400, "the message carried more than the cut header: " + exception.Message.Length.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ALongHeaderOfTheSizeCheck_IsShownCutAndEscaped()
    {
        string header = "\u001B]0;title\u0007" + new string('z', 100_000);

        GitCliException exception = Assert.Throws<GitCliException>(
            () => GitCli.ReadObjectSizes(Encoding.Latin1.GetBytes(header + "\n"), [Id], 100, _check, Token));

        AssertOwnFailure(exception);
        Assert.Contains(@"no known form: \u001B]0;title\u0007zzz", exception.Message, StringComparison.Ordinal);
        Assert.Contains(" [header cut at 200 bytes].", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001B', exception.Message);
        Assert.True(exception.Message.Length < 400, "the message carried more than the cut header: " + exception.Message.Length.ToString(CultureInfo.InvariantCulture));
    }
}
