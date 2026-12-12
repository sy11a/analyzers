using Sy11a.Cli;
using Sy11a.Opsec.Cli;

namespace Sy11a.Opsec;

// The tool's whole entry flow - the AppDomain hook, the invocation configuration, the
// parse, the usage-error report, the invoke, the internal-error report - lives in the
// shared entry point (Sy11a.Cli.ToolEntry); Main hands it the tool's name, the tool's
// command line and nothing else. The one failure the shared catch hands back on purpose
// is a cancellation (R-002: it exits 2 like every unplanned failure): it is answered
// here with the same shared report the AppDomain hook answers it with on another thread,
// through the entry's own detail mask (m4 of the review over #1300 + #1305) - the run's
// masks themselves are bound by the entry the moment it is built, before any word of the
// tool is shown.
internal static class Program
{
    private const string ToolName = "sy11a-opsec";

    private static async Task<int> Main(string[] args)
    {
        OpsecToolEntry entry = new();
        try
        {
            return await ToolEntry.RunAsync(ToolName, entry, args).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            return ToolEntry.ReportUnexpected(ToolName, ex, Console.Error, text => entry.MaskDetail(text));
        }
    }
}
