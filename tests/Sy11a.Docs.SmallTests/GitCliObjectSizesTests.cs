using System.Text;
using Sy11a.Docs.Repository;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The answers of <c>git cat-file --batch-check</c>, read from crafted bytes instead of a git process: one header
/// <c>&lt;oid&gt; &lt;type&gt; &lt;size&gt;</c> or <c>&lt;oid&gt; missing</c> per id, in the order asked. A blob at or under the bound
/// answers its size; any other object, or a blob above the bound, answers -1 (never read).
/// </summary>
public sealed class GitCliObjectSizesTests
{
    private const string First = "0123456789abcdef0123456789abcdef01234567";
    private const string Second = "89abcdef0123456789abcdef0123456789abcdef";
    private const string Third = "fedcba9876543210fedcba9876543210fedcba98";
    private const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Prefix = "git cat-file --batch-check: ";

    private static readonly string[] _arguments = ["cat-file", "--batch-check"];

    // The sizes read from the text (one byte per character) for the ids.
    private static long[] Read(string stdout, string[] ids, int maxBytes = 100)
        => GitCli.ReadObjectSizes(Encoding.Latin1.GetBytes(stdout), ids, maxBytes, _arguments, TestContext.Current.CancellationToken);

    private static GitCliException Fail(string stdout, params string[] ids)
        => Assert.Throws<GitCliException>(() => Read(stdout, ids));

    // A failure of this client's own making: no exit code, no stderr, no breach kind, the arguments of the call.
    private static void AssertOwnFailure(GitCliException exception, string message)
    {
        Assert.Equal(Prefix + message, exception.Message);
        Assert.Equal(GitReadBreachKind.None, exception.Kind);
        Assert.Null(exception.ExitCode);
        Assert.Equal(string.Empty, exception.StandardError);
        Assert.Equal(_arguments, exception.Arguments);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public void TheSizesOfSeveralAnswersAreReadInTheOrderOfTheIds()
    {
        long[] sizes = Read(First + " blob 3\n" + Second + " tree 10\n" + Third + " blob 0\n", [First, Second, Third]);

        Assert.Equal([3L, -1L, 0L], sizes);
    }

    [Theory]
    [InlineData("blob", "100", 100, 100L)]
    [InlineData("blob", "101", 100, -1L)]
    [InlineData("blob", "0", 100, 0L)]
    [InlineData("blob", "0", 0, 0L)]
    [InlineData("blob", "1", 0, -1L)]
    [InlineData("blob", "007", 100, 7L)]
    [InlineData("blob", "9223372036854775807", int.MaxValue, -1L)]
    [InlineData("tree", "5", 100, -1L)]
    [InlineData("commit", "5", 100, -1L)]
    [InlineData("tag", "5", 100, -1L)]
    [InlineData("tree", "0", 100, -1L)]
    [InlineData("BLOB", "5", 100, -1L)]
    public void TheSizeOfAnAnswerIsKeptOnlyForABlobAtOrUnderTheBound(string type, string size, int maxBytes, long expected)
    {
        long[] sizes = Read(First + " " + type + " " + size + "\n", [First], maxBytes);

        Assert.Equal([expected], sizes);
    }

    [Fact]
    public void ASha256IdIsReadLikeASha1Id()
        => Assert.Equal([7L], Read(Sha256 + " blob 7\n", [Sha256]));

    [Fact]
    public void ZeroIdsWithNoOutputAnswerNoSizes()
        => Assert.Empty(Read(string.Empty, []));

    [Fact]
    public void ALastAnswerWithoutItsNewlineIsStillRead()
    {
        long[] sizes = Read(First + " blob 3\n" + Second + " blob 4", [First, Second]);

        Assert.Equal([3L, 4L], sizes);
    }

    [Theory]
    [InlineData(First + " missing\n", First)]
    [InlineData(First + " blob 1\n" + Second + " missing\n", Second)]
    [InlineData(First + " missing", First)]
    public void AMissingObjectIsAGitFailureNamingTheId(string stdout, string missing)
    {
        GitCliException exception = Fail(stdout, First, Second);

        AssertOwnFailure(exception, "the repository holds no object for '" + missing + "', an object the index names.");
    }

    [Theory]
    [InlineData(First + " blob")]
    [InlineData(First)]
    [InlineData("")]
    [InlineData(First + " blob 3 4")]
    [InlineData(First + "  blob 3")]
    [InlineData(" " + First + " blob 3")]
    [InlineData(Second + " blob 3")]
    [InlineData(Second + " missing")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF01234567 blob 3")]
    [InlineData(First + " blob x")]
    [InlineData(First + " blob -1")]
    [InlineData(First + " blob +3")]
    [InlineData(First + " blob  3")]
    [InlineData(First + " blob 3 ")]
    [InlineData(First + " blob 3.0")]
    [InlineData(First + " blob 1e3")]
    [InlineData(First + " blob ")]
    [InlineData(First + " blob 9223372036854775808")]
    [InlineData(First + " blob 99999999999999999999")]
    [InlineData(First + " blob 3\r")]
    [InlineData(First + " ambiguous")]
    [InlineData(First + " missing extra")]
    [InlineData(First + " missing\r")]
    public void AnAnswerInNoKnownFormIsAGitFailure(string header)
    {
        GitCliException exception = Fail(header + "\n", First);

        // The header is shown escaped (#1246 item 4): a carriage return is written as its escape.
        AssertOwnFailure(
            exception,
            "the size check of git held an answer in no known form: " + header.Replace("\r", @"\u000D", StringComparison.Ordinal) + ".");
    }

    [Fact]
    public void AnAnswerInNoKnownFormAfterAGoodOneIsAGitFailure()
    {
        GitCliException exception = Fail(First + " blob 3\n" + Second + " blob x\n", First, Second);

        AssertOwnFailure(exception, "the size check of git held an answer in no known form: " + Second + " blob x.");
    }

    [Theory]
    [InlineData("", First)]
    [InlineData(First + " blob 3\n", Second)]
    [InlineData(First + " blob 3", Second)]
    public void AnOutputThatEndsBeforeTheAnswerOfAnIdIsAGitFailure(string stdout, string unanswered)
    {
        GitCliException exception = Fail(stdout, First, Second);

        AssertOwnFailure(exception, "the size check of git ended before the answer to '" + unanswered + "'.");
    }

    [Theory]
    [InlineData(First + " blob 3\n" + Second + " blob 4\n")]
    [InlineData(First + " blob 3\n\n")]
    [InlineData(First + " blob 3\nx")]
    [InlineData(First + " blob 3\n" + First + " blob 3\n")]
    public void AnAnswerNoIdAskedForIsAGitFailure(string stdout)
    {
        GitCliException exception = Fail(stdout, First);

        AssertOwnFailure(exception, "the size check of git held an answer no id asked for.");
    }

    [Fact]
    public void OutputForZeroIdsIsAnAnswerNoIdAskedFor()
    {
        GitCliException exception = Fail(First + " blob 3\n");

        AssertOwnFailure(exception, "the size check of git held an answer no id asked for.");
    }

    // Fails on 52bed11c (#1246): the id went into the message as it is. It is the repository's text all the same, so a
    // control character and a backtick are shown escaped, the way a header is.
    [Fact]
    public void AnIdWithAControlCharacterAndABacktick_IsShownEscapedInTheMessage()
    {
        GitCliException exception = Fail(string.Empty, "ab\u0001c`d");

        AssertOwnFailure(exception, @"the size check of git ended before the answer to 'ab\u0001c\u0060d'.");
    }

    // Fails on 3d8736e8 (#1246): a quote went into the message as it is and closed the quotes around the id. It is shown
    // as its escape, so the id cannot end the quoted text early.
    [Fact]
    public void AnIdWithAQuote_IsShownWithTheQuoteEscapedInTheMessage()
    {
        GitCliException exception = Fail(string.Empty, "ab'cd");

        AssertOwnFailure(exception, @"the size check of git ended before the answer to 'ab\u0027cd'.");
    }

    // Fails on 52bed11c (#1246): an id past the 64 characters of a SHA-256 id is cut there, and the cut is said.
    [Fact]
    public void AnIdLongerThanASha256Id_IsCutAt64CharactersAndTheCutIsSaid()
    {
        string id = new('a', 100);

        GitCliException exception = Fail(id + " missing\n", id);

        AssertOwnFailure(exception, "the repository holds no object for '" + new string('a', 64) + "' [id cut], an object the index names.");
    }

    [Fact]
    public void ACancelledReadStopsWithTheCancellation()
    {
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        _ = Assert.Throws<OperationCanceledException>(
            () => GitCli.ReadObjectSizes(Encoding.Latin1.GetBytes(First + " blob 3\n"), [First], 100, _arguments, cancelled.Token));
    }
}
