using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.SmallTests;

public sealed class UnexpectedExceptionTests
{
    [Fact]
    public void ReportUnexpected_ReturnsTwo()
    {
        using StringWriter error = new();

        int exitCode = Program.ReportUnexpected(new InvalidOperationException("boom"), error);

        Assert.Equal(2, exitCode);
    }

    [Fact]
    public void ReportUnexpected_FirstLineNamesTypeAndMessage()
    {
        using StringWriter error = new();

        _ = Program.ReportUnexpected(new InvalidOperationException("boom"), error);

        string firstLine = error.ToString().Split('\n')[0].TrimEnd('\r');
        Assert.Equal("sy11a-catalog: internal error: System.InvalidOperationException: boom", firstLine);
    }

    [Fact]
    public void ReportUnexpected_WritesFullExceptionText()
    {
        using StringWriter error = new();
        InvalidOperationException exception = new("boom", new IOException("inner"));

        _ = Program.ReportUnexpected(exception, error);

        Assert.Contains(exception.ToString(), error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ReportUnexpected_NullException_WritesBareLineAndReturnsTwo()
    {
        using StringWriter error = new();

        int exitCode = Program.ReportUnexpected(exception: null, error);

        Assert.Equal(2, exitCode);
        Assert.Equal("sy11a-catalog: internal error" + Environment.NewLine, error.ToString());
    }
}
