using System.CommandLine;
using Sy11a.Deps.Mirror;
using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// The command line behind the entry point (case 0011 slice 1.2): build
// the root, parse, invoke. `Program` names no type of the mirror; the
// default mirror options — the cache directory and the handler — are
// wired here, one layer down.
internal static class DepsCommandLine
{
    internal static async Task<int> RunAsync(string[] args, InvocationConfiguration configuration, TimeProvider time, CancellationToken ct)
    {
        MirrorOptions mirror;
        try
        {
            mirror = MirrorOptions.Default();
        }

        // #1094 (the #972 review's minor 1): the mirror's cache root cannot
        // be computed under a home that is not an absolute path, and the
        // mirror would then write into a directory relative to the working
        // directory. The refusal is answered with the tool's own failure
        // shape - the stderr line and the exit 2 every other mirror failure
        // uses - and never as an exception out of the run.
        catch (ToolCacheRootException ex)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync("sy11a-deps: " + ex.Message, CancellationToken.None).ConfigureAwait(false);
            return CheckExitCodes.ToolFailure;
        }

        return await RunAsync(args, configuration, time, mirror, HostOptions.Default(), ct).ConfigureAwait(false);
    }

    // The full seam: tests pass their own platform too, so a run never
    // reads the dotnet of the machine it runs on.
    internal static async Task<int> RunAsync(
        string[] args, InvocationConfiguration configuration, TimeProvider time, MirrorOptions mirror, HostOptions host, CancellationToken ct)
    {
        RootCommand root = CliRoot.Build(time, mirror, host);
        ParseResult parseResult = root.Parse(args);
        int exitCode = await parseResult.InvokeAsync(configuration, ct).ConfigureAwait(false);

        // R-002: a usage error exits 2; the default parse-error action prints the error and the help, but returns 1.
        return parseResult.Errors.Count > 0 ? 2 : exitCode;
    }
}
