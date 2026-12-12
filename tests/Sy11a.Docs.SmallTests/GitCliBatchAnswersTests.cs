using System.Text;
using Sy11a.Docs.Repository;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The answers of <c>git cat-file --batch</c> (#781), read from crafted bytes instead of a git process: a header
/// <c>&lt;oid&gt; &lt;type&gt; &lt;size&gt;</c>, the bytes and a newline, or <c>&lt;oid&gt; missing</c>, one answer per id in the order asked.
/// The bytes go through the parser the live read uses (<c>GitCli.ReadBatchAnswers</c>, #1246 item 7), with the size the size
/// check named for each id: the kept ids are blobs at or under the bound, so an answer of another type or size is refused
/// (GitCliBatchVerdictTests).
/// </summary>
public sealed class GitCliBatchAnswersTests
{
    private static readonly string[] _arguments = ["cat-file", "--batch"];

    private static string Decode(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    // The answers read from the text (one byte per character) for the ids, each named by its size check with the size given.
    private static Task<List<string>> ReadAsync(string stream, string[] ids, long[] sizes, Func<byte[], string>? decode = null)
    {
        return Task.FromResult(GitCli.ReadBatchAnswers(
            Encoding.Latin1.GetBytes(stream), ids, sizes, decode ?? (bytes => Decode(bytes)), _arguments, TestContext.Current.CancellationToken));
    }

    // A read that fails as a git failure, each id named by its size check with the size given; the message of that failure.
    private static async Task<string> FailureMessageAsync(string stream, long[] sizes, params string[] ids)
    {
        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(async () => await ReadAsync(stream, ids, sizes));
        return exception.Message;
    }

    [Fact]
    public async Task ABlobIsReadAndTheStreamStaysInStepForTheNextAnswerAsync()
    {
        List<string> answers = await ReadAsync("a blob 3\nfoo\nb blob 2\nhi\nc blob 0\n\n", ["a", "b", "c"], [3, 2, 0]);

        Assert.Equal(["foo", "hi", string.Empty], answers);
    }

    [Fact]
    public async Task ABlobAtTheBoundIsKeptAsync()
        => Assert.Equal(["abc"], await ReadAsync("a blob 3\nabc\n", ["a"], [3]));

    [Fact]
    public async Task AMissingObjectIsAGitFailureNamingTheIdAsync()
    {
        string message = await FailureMessageAsync("a blob 1\nx\nb missing\n", [1, 1], "a", "b");

        Assert.Contains("'b'", message, StringComparison.Ordinal);
    }

    // The reasons of an output that ends too early: before the header of the answer, or before the bytes of its blob and
    // the newline after them are whole.
    private const string EndedBeforeTheAnswer = "the batch output of git ended before the answer to 'a'.";

    private const string BlobInNoKnownForm = "the batch output of git held the bytes of a blob in no known form.";

    // Every row's header names the size its check named too, so the size and the type agree and only the cut is wrong.
    [Theory]
    [InlineData("", 3L, EndedBeforeTheAnswer)]
    [InlineData("a blob 3\n", 3L, BlobInNoKnownForm)]
    [InlineData("a blob 3\nfo", 3L, BlobInNoKnownForm)]
    [InlineData("a blob 3\nfoo", 3L, BlobInNoKnownForm)]
    [InlineData("a blob 3\nfooX", 3L, BlobInNoKnownForm)]
    [InlineData("a blob 10\n012", 10L, BlobInNoKnownForm)]
    [InlineData("a blob 4\nxx", 4L, BlobInNoKnownForm)]
    [InlineData("a blob 3", 3L, BlobInNoKnownForm)]
    public async Task ATruncatedAnswerIsAGitFailureAsync(string stream, long size, string reason)
    {
        string message = await FailureMessageAsync(stream, [size], "a");

        Assert.EndsWith(reason, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWholeBlobOfAnotherSizeThanItsCheckNamedIsAGitFailureAsync()
    {
        string message = await FailureMessageAsync("a blob 4\nfooo\n", [3], "a");

        Assert.EndsWith(
            "the batch answer to 'a' is not the blob of 3 bytes its size check named: a blob 4.",
            message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWholeAnswerOfAnotherTypeThanBlobIsAGitFailureAsync()
    {
        string message = await FailureMessageAsync("a tree 3\nfoo\n", [3], "a");

        Assert.EndsWith(
            "the batch answer to 'a' is not the blob of 3 bytes its size check named: a tree 3.",
            message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStreamThatEndsBeforeTheAnswerOfTheNextIdIsAGitFailureAsync()
    {
        string message = await FailureMessageAsync("a blob 1\nx\n", [1, 1], "a", "b");

        Assert.Contains("'b'", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("garbage\n")]
    [InlineData("a blob\n")]
    [InlineData("a blob 3 4\nfoo\n")]
    [InlineData("a blob x\nfoo\n")]
    [InlineData("a blob -1\n\n")]
    [InlineData("a missing extra\n")]
    [InlineData("b blob 3\nfoo\n")]
    [InlineData("b missing\n")]
    public async Task AHeaderInNoKnownFormIsAGitFailureAsync(string stream)
        => await FailureMessageAsync(stream, [3], "a");

    [Fact]
    public async Task AnExceptionOfTheDecodeTravelsAndEndsTheReadAsync()
    {
        int decoded = 0;
        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAsync(
                "a blob 1\nx\nb blob 1\ny\n",
                ["a", "b"],
                [1, 1],
                decode: _ =>
                {
                    decoded++;
                    throw new InvalidOperationException("the bound of the texts");
                }));

        Assert.Equal("the bound of the texts", exception.Message);
        Assert.Equal(1, decoded);
    }

    // Fails on 52bed11c (#1246): the id went into the message as it is; a control character and a backtick are shown
    // escaped now.
    [Fact]
    public async Task AnIdWithAControlCharacterAndABacktick_IsShownEscapedInTheMessageAsync()
    {
        string message = await FailureMessageAsync(string.Empty, [3], "a\u001Bb`c");

        Assert.EndsWith(@"the batch output of git ended before the answer to 'a\u001Bb\u0060c'.", message, StringComparison.Ordinal);
    }

    // Fails on 3d8736e8 (#1246): a quote went into the message as it is and closed the quotes around the id; it is shown
    // as its escape now.
    [Fact]
    public async Task AnIdWithAQuote_IsShownWithTheQuoteEscapedInTheMessageAsync()
    {
        string message = await FailureMessageAsync(string.Empty, [3], "a'b");

        Assert.EndsWith(@"the batch output of git ended before the answer to 'a\u0027b'.", message, StringComparison.Ordinal);
    }

    // Fails on 52bed11c (#1246): an id past 64 characters is cut there, and the cut is said.
    [Fact]
    public async Task AnIdLongerThanASha256Id_IsCutAt64CharactersAndTheCutIsSaidAsync()
    {
        string id = new('b', 100);

        string message = await FailureMessageAsync(id + " missing\n", [3], id);

        Assert.EndsWith("the repository holds no object for '" + new string('b', 64) + "' [id cut], an object the index names.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledReadStopsWithTheCancellationAsync()
    {
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        byte[] stdout = "a blob 1\nx\n"u8.ToArray();

        _ = Assert.ThrowsAny<OperationCanceledException>(
            () => GitCli.ReadBatchAnswers(stdout, ["a"], [1], bytes => Decode(bytes), _arguments, cancelled.Token));
    }
}
