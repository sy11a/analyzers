using System.Text;

namespace Sy11a.Cli.SmallTests;

/// <summary>
/// One run of an entry point with the console of the test process redirected: stdout to a string (or to a
/// <see cref="ClosedWriter"/>, which makes every write fail the way a closed console does), stderr to a string, both put
/// back after. The console is process wide, so a caller runs in a collection nothing runs beside. Linked into the tools' entry
/// tests (Sy11a.Opsec.SmallTests).
/// </summary>
internal static class ConsoleCapture
{
    public static async Task<(int ExitCode, string Output, string Error)> RunAsync(Func<Task<int>> run, bool closedConsole = false)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        await using TextWriter output = closedConsole ? new ClosedWriter() : new StringWriter();
        await using StringWriter error = new();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            int exitCode = await run();
            return (exitCode, closedConsole ? string.Empty : output.ToString()!, error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    /// <summary>
    /// A console that is closed: every write and every flush throws.
    /// </summary>
    internal sealed class ClosedWriter : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value) => throw new IOException("the console is closed");

        public override void Write(string? value) => throw new IOException("the console is closed");

        public override void Flush() => throw new IOException("the console is closed");
    }
}
