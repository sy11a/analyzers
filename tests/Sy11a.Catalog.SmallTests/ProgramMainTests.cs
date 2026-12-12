using System.Reflection;
using System.Text;
using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.SmallTests;

/// <summary>
/// The entry point of sy11a-catalog, started the way the installed tool starts it (the private <c>Main</c>, through reflection) with
/// the console of the test process redirected: an exception from the command's own thread is reported and the run exits 2,
/// and a normal run exits 0. The console is process wide, so these rows share one collection that nothing runs beside.
/// </summary>
[Collection(ProgramMainConsoleSerial.Name)]
public sealed class ProgramMainTests
{
    // Main with the console redirected to the given writers for the run, restored afterwards.
    private static async Task<int> RunMainAsync(TextWriter output, TextWriter error, string[] args)
    {
        MethodInfo main = typeof(Program).GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!;
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            return await (Task<int>)main.Invoke(null, [args])!;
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
        await using StringWriter error = new();
        await using ThrowingWriter blocked = new();

        int exitCode = await RunMainAsync(blocked, error, ["--help"]);

        Assert.Equal(2, exitCode);
        Assert.StartsWith("sy11a-catalog: internal error: System.IO.IOException", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Main_PrintsTheHelpAndExitsZeroAsync()
    {
        await using StringWriter output = new();
        await using StringWriter error = new();

        int exitCode = await RunMainAsync(output, error, ["--help"]);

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
