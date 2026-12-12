namespace Sy11a.Deps.SmallTests;

/// <summary>
/// What the tool prints for an exception nobody handled: one line with the type and the message, the full text, and exit 2.
/// </summary>
public sealed class ProgramReportUnexpectedTests
{
    [Fact]
    public void ReportUnexpected_without_an_exception_prints_one_line_and_returns_2()
    {
        using StringWriter error = new();

        int exitCode = Program.ReportUnexpected(exception: null, error);

        Assert.Equal(2, exitCode);
        Assert.Equal("sy11a-deps: internal error" + Environment.NewLine, error.ToString());
    }

    [Fact]
    public void ReportUnexpected_with_an_exception_prints_its_type_message_and_full_text_and_returns_2()
    {
        using StringWriter error = new();
        InvalidOperationException exception = new("the reason");

        int exitCode = Program.ReportUnexpected(exception, error);

        Assert.Equal(2, exitCode);
        string[] lines = error.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("sy11a-deps: internal error: System.InvalidOperationException: the reason", lines[0]);
        Assert.Equal(exception.ToString().Split(Environment.NewLine)[0], lines[1]);
    }
}
