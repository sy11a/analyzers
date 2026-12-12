using System.CommandLine;

namespace Sy11a.Test.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Environment.Exit(ReportUnexpected(e.ExceptionObject as Exception, Console.Error));
        InvocationConfiguration configuration = new()
        {
            EnableDefaultExceptionHandler = false,
            // #246: System.CommandLine cancels the handler's token as soon as SIGTERM/SIGINT arrives.
            // `ProcessTerminationTimeout` is how long it then waits for the handler to return before the process ends anyway.
            ProcessTerminationTimeout = TimeSpan.FromSeconds(30),
        };
        try
        {
            return await CliRoot.Build().Parse(args).InvokeAsync(configuration, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An exception from the command's own thread is reported here and the run exits 2 (R-002); the
            // AppDomain hook above stays for an exception on another thread, and a cancellation keeps its old path
            // through that hook, which exits 2 too.
            return ReportUnexpected(ex, Console.Error);
        }
    }

    internal static int ReportUnexpected(Exception? exception, TextWriter error)
    {
        if (exception is null)
        {
            error.WriteLine("sy11a-test: internal error");
            return 2;
        }

        error.WriteLine($"sy11a-test: internal error: {exception.GetType().FullName}: {exception.Message}");
        error.WriteLine(exception.ToString());
        return 2;
    }
}
