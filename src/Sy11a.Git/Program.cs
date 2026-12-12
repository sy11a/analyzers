using System.CommandLine;
using Sy11a.Git.Cli;

namespace Sy11a.Git;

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
            return await RunAsync(args, configuration, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An exception from the command's own thread is reported here and the run exits 2 (R-002); the
            // AppDomain hook above stays for an exception on another thread, and a cancellation keeps its old path
            // through that hook, which exits 2 too.
            return ReportUnexpected(ex, Console.Error);
        }
    }

    internal static async Task<int> RunAsync(string[] args, InvocationConfiguration configuration, CancellationToken cancellationToken)
    {
        RootCommand root = CliRoot.Build();
        ParseResult parseResult = root.Parse(args);
        int exitCode = await parseResult.InvokeAsync(configuration, cancellationToken).ConfigureAwait(false);

        // R-002: a usage error exits 2 with a report; the default parse-error action prints the error and the help, but returns 1.
        return parseResult.Errors.Count > 0
            ? await CliRoot.ReportUsageErrorAsync(root, parseResult, args, cancellationToken).ConfigureAwait(false)
            : exitCode;
    }

    internal static int ReportUnexpected(Exception? exception, TextWriter error)
    {
        if (exception is null)
        {
            error.WriteLine("sy11a-git: internal error");
            return 2;
        }

        error.WriteLine($"sy11a-git: internal error: {exception.GetType().FullName}: {exception.Message}");
        error.WriteLine(exception.ToString());
        return 2;
    }
}
