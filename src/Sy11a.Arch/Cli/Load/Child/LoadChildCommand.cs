using Sy11a.Gate;

namespace Sy11a.Arch.Cli.Load.Child;

// The hidden `__load` subcommand (#1369 S2b, plan section 1.1): the load
// child the parent starts in the build sandbox (LoadChildRunner). In order:
// the request (LoadRequestFile, read before any repository code runs), the
// pinned MSBuild (ChildMSBuild, #1383), the workspace load of every target
// (ChildWorkspaceLoad), then the results: every target's Ok result and exit
// 0, or the Failed result in the first target's file and exit 2
// (LoadChildProtocol). Stdout and stderr are only an output tail for the
// parent's diagnostics; they are never parsed.
//
// Nothing here is trusted by the parent: repository code runs in this
// process (the generators) and its BuildHost (the targets), and the parent
// reads the result as hostile input (LoadResultReader).
internal static class LoadChildCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (RequestPath(arguments) is not { } requestPath)
        {
            await Console.Error.WriteLineAsync($"sy11a-arch: {LoadChildProtocol.Subcommand} takes {LoadChildProtocol.RequestOption} <file> only; it is the sandboxed load child, started by the tool itself (#1369)", cancellationToken).ConfigureAwait(false);
            return LoadChildProtocol.UsageExit;
        }

        return await PhaseTiming.TimeAsync(LoadPhases.ChildMain, async () => await LoadAsync(requestPath, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private static async Task<int> LoadAsync(string requestPath, CancellationToken cancellationToken)
    {
        LoadRequest request = LoadRequestFile.Read(requestPath);
        LoadOutcome.Failed? refusal = await PhaseTiming.TimeAsync(
            LoadPhases.ChildMSBuild,
            async () => await ChildMSBuild.RegisterAsync([.. request.Targets.Select(static target => target.EntryFile)], cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        if (refusal is not null)
        {
            return WriteFailed(request, refusal);
        }

        ChildLoadOutcome outcome = await ChildWorkspaceLoad.LoadAllAsync(request, cancellationToken).ConfigureAwait(false);
        if (outcome.Failure is not null)
        {
            return WriteFailed(request, outcome.Failure);
        }

        PhaseTiming.Time(LoadPhases.ChildWrite, () => WriteAll(request, outcome.Results));
        return LoadChildProtocol.OkExit;
    }

    private static void WriteAll(LoadRequest request, IReadOnlyList<LoadResult> results)
    {
        for (int i = 0; i < request.Targets.Count; i++)
        {
            LoadResultWriter.Write(results[i], request.Targets[i].ResultFile);
        }
    }

    // `__load --request <file>`, with BuildProcess's node-reuse switch
    // allowed as the last argument; anything else is refused.
    private static string? RequestPath(IReadOnlyList<string> arguments)
    {
        int count = arguments.Count is 4 && string.Equals(arguments[3], LoadChildProtocol.NodeReuseSwitch, StringComparison.Ordinal) ? 3 : arguments.Count;
        return count is 3
            && string.Equals(arguments[0], LoadChildProtocol.Subcommand, StringComparison.Ordinal)
            && string.Equals(arguments[1], LoadChildProtocol.RequestOption, StringComparison.Ordinal)
            && Path.IsPathFullyQualified(arguments[2])
                ? arguments[2]
                : null;
    }

    private static int WriteFailed(LoadRequest request, LoadOutcome.Failed failure)
    {
        LoadRequestTarget first = request.Targets[0];
        LoadResultWriter.Write(LoadResultWriter.Failed(first.Nonce, failure), first.ResultFile);
        return LoadChildProtocol.FailedExit;
    }
}
