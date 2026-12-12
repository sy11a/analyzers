using System.Reflection;
using System.Text;
using Sy11a.Cli.SmallTests;
using Sy11a.Opsec.Inputs;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The entry point of sy11a-opsec on the shared tool entry (Sy11a.Cli.ToolEntry), started the way the installed tool starts
/// it (the private <c>Main</c>, through reflection) with the console of the test process redirected (the shared capture of
/// Sy11a.Cli.SmallTests, linked): the help of <c>check</c> exits 0, and an exception from the command's own thread - a
/// console that is closed - is the "sy11a-opsec: internal error" line and exit 2. Neither row reaches git.
/// </summary>
[Collection(ProcessWideSerial.Name)]
public sealed class ProgramMainTests
{
    private static readonly string[] _checkHelp = ["check", "--help"];

    private static readonly MethodInfo _main = typeof(Program).GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!;

    [Theory]
    [InlineData("check --help", false, 0, "--staged")]
    [InlineData("check --help", false, 0, "--output")]
    [InlineData("--help", true, 2, "sy11a-opsec: internal error: System.IO.IOException: the console is closed")]
    public async Task Main_answers_the_help_and_reports_a_failure_of_the_command_thread_as_the_tools_internal_errorAsync(
        string commandLine, bool closedConsole, int exit, string expected)
    {
        string[] args = commandLine.Split(' ');

        (int exitCode, string output, string error) = await ConsoleCapture.RunAsync(
            async () => await (Task<int>)_main.Invoke(null, [args])!,
            closedConsole);

        Assert.Equal(exit, exitCode);
        Assert.Contains(expected, closedConsole ? error : output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancellation_out_of_the_run_is_the_tools_internal_error_through_its_detail_maskAsync()
    {
        // m4 of the review of #1300/#1305: the shared entry hands a cancellation back to Main, which reports it through the
        // opsec entry's detail mask - a fragment in the failure's words is never written.
        ProtectedText.Register([new ProtectedFragment("zzqvendor", 1)]);
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        await using CancellingWriter output = new();
        await using StringWriter error = new();
        int exitCode;
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            exitCode = await (Task<int>)_main.Invoke(null, [_checkHelp])!;
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            ProtectedText.Register([]);
        }

        Assert.Equal(2, exitCode);
        string report = error.ToString();
        Assert.StartsWith("sy11a-opsec: internal error: System.OperationCanceledException: the run of *** was cancelled", report, StringComparison.Ordinal);
        Assert.DoesNotContain("zzqvendor", report, StringComparison.OrdinalIgnoreCase);
    }

    // A console whose every write is cancelled: the help of `check` throws an OperationCanceledException from the command's
    // own thread, which the shared catch hands back to Main.
    private sealed class CancellingWriter : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value) => throw new OperationCanceledException("the run of zzqvendor was cancelled");

        public override void Write(string? value) => throw new OperationCanceledException("the run of zzqvendor was cancelled");
    }
}
