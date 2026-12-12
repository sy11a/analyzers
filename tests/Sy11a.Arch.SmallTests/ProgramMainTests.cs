using System.Reflection;
using System.Text;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The entry point of sy11a-arch, started the way the installed tool starts it (the private <c>Main</c>, through reflection) with
/// the console of the test process redirected: an exception from the command's own thread is reported and the run exits 2,
/// and a normal run exits 0. The console is process wide, so these rows share one collection that nothing runs beside.
/// </summary>
[Collection(ProgramMainConsoleSerial.Name)]
public sealed class ProgramMainTests
{
    // Runs Main with the console's output going to output and its error to a fresh writer, and puts the console back: the
    // exit code and what went to the error.
    private static async Task<(int ExitCode, string Error)> RunMainAsync(TextWriter output, params string[] args)
    {
        MethodInfo main = typeof(Program).GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!;
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        await using StringWriter error = new();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);

            int exitCode = await (Task<int>)main.Invoke(null, [args])!;

            return (exitCode, error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task Main_ReportsAnExceptionFromTheCommandThreadAndExitsTwoAsync()
    {
        await using ThrowingWriter blocked = new();

        (int exitCode, string error) = await RunMainAsync(blocked, "--help");

        Assert.Equal(2, exitCode);
        Assert.StartsWith("sy11a-arch: internal error: System.IO.IOException", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Main_PrintsTheHelpAndExitsZeroAsync()
    {
        await using StringWriter output = new();

        (int exitCode, _) = await RunMainAsync(output, "--help");

        Assert.Equal(0, exitCode);
        Assert.NotEmpty(output.ToString());
    }

    private sealed class ThrowingWriter : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value) => throw new IOException("the console is closed");

        public override void Write(string? value) => throw new IOException("the console is closed");

        public override void Flush() => throw new IOException("the console is closed");
    }
}
