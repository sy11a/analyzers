using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// #506: `OutputTail.TailWithFirstException` keeps the last N non-empty lines of a Stryker run and, when the first
// "Exception: " line sits above them, puts that line and "..." in front, so the named root cause (the
// FileNotFoundException of the 10-19 nightly) is not cut off by the tail.
public sealed class OutputTailTests
{
    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    [Fact]
    public void TailWithFirstException_WithoutAnExceptionLine_IsThePlainTail()
        => Assert.Equal(Lines("c", "d"), OutputTail.TailWithFirstException("a\nb\nc\nd\n", 2));

    [Fact]
    public void TailWithFirstException_WithTheExceptionLineInsideTheTail_IsThePlainTail()
    {
        const string Output = "a\nb\nSystem.IO.FileNotFoundException: Could not find file 'X.cs'.\nd\n";

        Assert.Equal(
            Lines("System.IO.FileNotFoundException: Could not find file 'X.cs'.", "d"),
            OutputTail.TailWithFirstException(Output, 2));
    }

    [Fact]
    public void TailWithFirstException_WithTheExceptionLineAboveTheTail_PutsItAndAnEllipsisInFront()
    {
        const string Output = "System.IO.FileNotFoundException: Could not find file 'X.cs'.\n   at A.B()\nb\nc\nd\n";

        Assert.Equal(
            Lines("System.IO.FileNotFoundException: Could not find file 'X.cs'.", "...", "c", "d"),
            OutputTail.TailWithFirstException(Output, 2));
    }

    [Fact]
    public void TailWithFirstException_WithTheExceptionLineJustAboveTheTail_PutsItInFront()
    {
        const string Output = "a\nSystem.Exception: boom\nc\nd\n";

        Assert.Equal(Lines("System.Exception: boom", "...", "c", "d"), OutputTail.TailWithFirstException(Output, 2));
    }

    [Fact]
    public void TailWithFirstException_WithFewerLinesThanTheTail_IsEveryLineOnce()
    {
        const string Output = "System.Exception: boom\nb\n";

        Assert.Equal(Lines("System.Exception: boom", "b"), OutputTail.TailWithFirstException(Output, 5));
    }

    [Fact]
    public void TailWithFirstException_IgnoresBlankLinesAndCarriageReturns()
    {
        const string Output = "System.Exception: boom\r\n\r\n   \r\na\r\n\r\nb\r\nc\r\n\r\n";

        string result = OutputTail.TailWithFirstException(Output, 2);

        Assert.Equal(Lines("System.Exception: boom", "...", "b", "c"), result);
        Assert.DoesNotContain('\r', result.Replace(Environment.NewLine, "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void TailWithFirstException_UsesOnlyTheFirstExceptionLine()
    {
        const string Output = "First.Exception: one\nSecond.Exception: two\nb\nc\nd\n";

        Assert.Equal(Lines("First.Exception: one", "...", "c", "d"), OutputTail.TailWithFirstException(Output, 2));
    }

    [Fact]
    public void TailWithFirstException_WithEmptyOutput_IsEmpty()
        => Assert.Equal(string.Empty, OutputTail.TailWithFirstException(string.Empty, 20));
}
