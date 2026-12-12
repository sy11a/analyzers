using System.CommandLine;

namespace Sy11a.Cli;

/// <summary>
/// The shared entry point of the CLI tools: the run around a tool's command
/// line. It owns the AppDomain hook for an exception nobody planned for, the
/// invocation without System.CommandLine's default exception handler, the
/// hand-off of a refused command line to the tool's usage-error report, the
/// invoke, and the internal-error report that exits 2. The tool supplies its
/// name and its <see cref="IToolEntry"/>; nothing of the run stays in the
/// tool's own program.
/// </summary>
public static class ToolEntry
{
    /// <summary>
    /// Runs one tool's command line: the hook first, then the parse, the
    /// tool's usage-error report when the parser refused the command line,
    /// and the invoke.
    /// </summary>
    /// <param name="toolName">The tool's own name: the prefix of its internal-error report.</param>
    /// <param name="entry">The tool's command line.</param>
    /// <param name="args">The command line as the process received it.</param>
    /// <returns>The exit code of the run.</returns>
    public static async Task<int> RunAsync(string toolName, IToolEntry entry, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(toolName);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(args);

        InstallUnhandledExit(toolName, entry);
        try
        {
            // The invocation without the default exception handler: what goes wrong
            // reaches the catch below, not System.CommandLine's exit-1 default.
            InvocationConfiguration configuration = new()
            {
                EnableDefaultExceptionHandler = false,
            };

            RootCommand root = entry.Build();
            ParseResult parseResult = root.Parse([.. args]);
            if (parseResult.Errors.Count > 0)
            {
                // A usage error exits 2 with a report; the default parse-error action
                // prints the error and the help, but returns 1.
                return await entry.ReportUsageErrorAsync(root, parseResult, args).ConfigureAwait(false);
            }

            return await parseResult.InvokeAsync(configuration, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An exception from the command's own thread is reported here and the run
            // exits 2; the AppDomain hook stays for an exception on another thread, and
            // a cancellation is handed back to the tool's entry, which answers it with
            // the same report and the same 2. The failure's words go through the
            // tool's own detail mask (IToolEntry.MaskDetail) when it bound one, so a
            // tool whose failures can carry its own secrets never quotes them raw.
            return ReportUnexpected(toolName, ex, Console.Error, text => entry.MaskDetail(text));
        }
    }

    /// <summary>
    /// The report of a failure nobody planned for: the tool's name, the
    /// failure's type and message, and its text - one value the writer puts
    /// out, and the same 2 from every caller of it. Each piece of the
    /// failure's own words goes through the detail mask when one was given,
    /// before it is written.
    /// </summary>
    /// <param name="toolName">The tool's own name: the prefix of the report.</param>
    /// <param name="exception">The failure, or null when nobody can say which one it was.</param>
    /// <param name="error">The surface the report is written to.</param>
    /// <param name="detailMask">The mask of the failure's words, or null to quote them as they are.</param>
    /// <returns>The exit of the report: 2.</returns>
    public static int ReportUnexpected(string toolName, Exception? exception, TextWriter error, Func<string, string>? detailMask = null)
    {
        // The detail mask is itself code on the failure path, and it can fail too (a
        // normaliser that chokes on a lone surrogate, n5 of the review over #1307):
        // whatever it throws, the report never becomes the runtime's own raw print of
        // the failure - a mask that throws shows `***`. A cancellation keeps flowing,
        // the same door the run's own catch leaves it (RunAsync above).
        string Mask(string text)
        {
            if (detailMask is not { } mask)
            {
                return text;
            }

            try
            {
                return mask(text);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return "***";
            }
        }

        string report = exception is null
            ? $"{toolName}: internal error"
            : $"{toolName}: internal error: {Mask(exception.GetType().FullName ?? string.Empty)}: {Mask(exception.Message)}{Environment.NewLine}{Mask(exception.ToString())}";
        error.WriteLine(report);
        return 2;
    }

    // The exit an exception nobody planned for: installed before the run starts,
    // so an exception on another thread exits 2 through the same report - and
    // through the tool's own detail mask, when it bound one.
    private static void InstallUnhandledExit(string toolName, IToolEntry entry)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Environment.Exit(
            ReportUnexpected(toolName, e.ExceptionObject as Exception, Console.Error, text => entry.MaskDetail(text)));
    }
}
