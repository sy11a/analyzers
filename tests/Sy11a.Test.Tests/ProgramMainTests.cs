using System.Reflection;
using System.Text;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

/// <summary>
/// The entry point of sy11a-test, started the way the installed tool starts it (the private <c>Main</c>, through reflection) with
/// the console of the test process redirected: an exception from the command's own thread is reported and the run exits 2,
/// and a normal run exits 0. The console is process wide, so these rows share one collection that nothing runs beside.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class ProgramMainTests
{
    // The private entry point the installed tool starts.
    private static readonly MethodInfo _main = typeof(Program).GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!;

    [Fact]
    public async Task Main_ReportsAnExceptionFromTheCommandThreadAndExitsTwoAsync()
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        await using StringWriter error = new();
        await using ThrowingWriter blocked = new();
        try
        {
            Console.SetOut(blocked);
            Console.SetError(error);

            string[] args = ["--help"];
            int exitCode = await (Task<int>)_main.Invoke(null, [args])!;

            Assert.Equal(2, exitCode);
            Assert.StartsWith("sy11a-test: internal error: System.IO.IOException", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task Main_PrintsTheHelpAndExitsZeroAsync()
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        await using StringWriter output = new();
        await using StringWriter error = new();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);

            string[] args = ["--help"];
            int exitCode = await (Task<int>)_main.Invoke(null, [args])!;

            Assert.Equal(0, exitCode);
            Assert.NotEmpty(output.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed class ThrowingWriter : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value) => throw new IOException("the console is closed");

        public override void Write(string? value) => throw new IOException("the console is closed");

        public override void Flush() => throw new IOException("the console is closed");
    }
}
