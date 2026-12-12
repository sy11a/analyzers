using System.CommandLine;
using Sy11a.Lint.Cli;

namespace Sy11a.Lint;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Environment.Exit(ReportUnexpected(e.ExceptionObject as Exception, Console.Error));
        InvocationConfiguration configuration = new()
        {
            EnableDefaultExceptionHandler = false,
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
            error.WriteLine("sy11a-lint: internal error");
            return 2;
        }

        error.WriteLine($"sy11a-lint: internal error: {exception.GetType().FullName}: {exception.Message}");
        error.WriteLine(exception.ToString());
        return 2;
    }
}
