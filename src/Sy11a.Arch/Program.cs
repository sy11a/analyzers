using System.CommandLine;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Cli.Load.Child;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch;

internal static class Program
{
    // Set (1) once Main has returned: the runtime's shutdown is then under
    // way (AppContext.OnProcessExit, coreclr_shutdown), and an exception
    // thrown there - an instrumented assembly's exit hook that cannot write
    // its file in the read-only sandbox, as in PR #1427 - reaches the
    // AppDomain hook while the shutdown is in progress (in PR #1427's dump on
    // the finalizer thread, with the main thread waiting for it).
    // Environment.Exit there waits for the shutdown in turn and the process
    // never ends; with the flag set the hook only reports, and the runtime
    // ends the process itself with a crash exit (non-zero, e.g. 134 for
    // SIGABRT, not the documented internal-error exit 2 of R-002; the load's
    // parent refuses any exit but 0 and 2 as SY-SANDBOX).
    private static int _mainReturned;

    internal static RootCommand BuildRoot()
    {
        RootCommand root = CliRoot.Build();
        root.Subcommands.Add(PackCommand.BuildCommand());
        root.Subcommands.Add(RulesCommand.BuildCommand());
        root.Subcommands.Add(SimilarCommand.BuildCommand());
        root.Subcommands.Add(RefsCommand.BuildCommand());
        return root;
    }

    private static async Task<int> Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => OnUnhandledException(e.ExceptionObject as Exception);
        try
        {
            return await RunAsync(args).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _mainReturned, 1);
        }
    }

    // Before Main returns, an exception on another thread exits the run 2
    // as before; after it, the hook reports and returns (see _mainReturned).
    private static void OnUnhandledException(Exception? exception)
    {
        int exitCode = ReportUnexpected(exception, Console.Error);
        if (Volatile.Read(ref _mainReturned) is not 0)
        {
            return;
        }

        Environment.Exit(exitCode);
    }

    private static async Task<int> RunAsync(string[] args)
    {
        InvocationConfiguration configuration = new()
        {
            EnableDefaultExceptionHandler = false,
        };
        try
        {
            // #1369 S2b: the hidden load child, started by the tool itself in
            // the build sandbox; dispatched before the command line is built,
            // so it is offered to no user and parses its own arguments.
            if (args is [LoadChildProtocol.Subcommand, ..])
            {
                return await LoadChildCommand.RunAsync(args, CancellationToken.None).ConfigureAwait(false);
            }

            RootCommand root = BuildRoot();
            return await root.Parse(args).InvokeAsync(configuration, CancellationToken.None).ConfigureAwait(false);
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
            error.WriteLine("sy11a-arch: internal error");
            return 2;
        }

        error.WriteLine($"sy11a-arch: internal error: {exception.GetType().FullName}: {exception.Message}");
        error.WriteLine(exception.ToString());
        return 2;
    }
}