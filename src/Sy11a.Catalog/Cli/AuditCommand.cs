using System.CommandLine;
using Sy11a.Gate.FileTree;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.Cli;

internal static class AuditCommand
{
    // The audit command's action: the body of the command, with the repository
    // root resolved when the action runs and the seven options read from the
    // parse.
    internal static Func<ParseResult, CancellationToken, Task<int>> Invocation(
        Option<string?> corpusOption,
        Option<string?> outputOption,
        Option<string?> onlyNameOption,
        Option<bool> keepOption,
        Option<bool> policyOption,
        Option<bool> noFetchOption,
        Option<string?> atOption,
        Func<string, GitProbeResult> showToplevel)
    {
        return async (parseResult, cancellationToken) =>
        {
            // The repository root, resolved when the action runs by the
            // gate's own git probe: a probe that refuses (no trusted git, a
            // start failure, a timeout) fails the command closed - the
            // refusal is on stderr and the exit code is 2 - and a probe
            // that finds no repository keeps the current directory as the
            // root.
            string? repositoryRoot = await RepositoryRoot.ResolveAsync(showToplevel).ConfigureAwait(false);
            if (repositoryRoot is null)
            {
                return 2;
            }

            return await RunAsync(
                parseResult,
                corpusOption,
                outputOption,
                onlyNameOption,
                keepOption,
                policyOption,
                noFetchOption,
                atOption,
                repositoryRoot,
                cancellationToken).ConfigureAwait(false);
        };
    }

    // The command body once the root is known: split from Invocation so the
    // fail-closed root check stays the first thing the action does.
    private static async Task<int> RunAsync(
        ParseResult parseResult,
        Option<string?> corpusOption,
        Option<string?> outputOption,
        Option<string?> onlyNameOption,
        Option<bool> keepOption,
        Option<bool> policyOption,
        Option<bool> noFetchOption,
        Option<string?> atOption,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        string? corpusPath = parseResult.GetValue(corpusOption);
        string? outputPath = parseResult.GetValue(outputOption);
        string? onlyName = parseResult.GetValue(onlyNameOption);
        bool keep = parseResult.GetValue(keepOption);
        bool usePolicy = parseResult.GetValue(policyOption);
        bool noFetch = parseResult.GetValue(noFetchOption);
        string? atPath = parseResult.GetValue(atOption);

        string? resolvedCorpus = await AuditPathResolver.ResolveCorpusPathAsync(repositoryRoot, corpusPath).ConfigureAwait(false);
        if (resolvedCorpus is null)
        {
            return 2;
        }

        string? resolvedAt = await AuditPathResolver.ResolveAtPathAsync(repositoryRoot, atPath).ConfigureAwait(false);
        if (atPath is not null && resolvedAt is null)
        {
            return 2;
        }

        string resolvedOutput = AuditPathResolver.ResolveOutputPath(repositoryRoot, outputPath, usePolicy);

        AuditInputs? inputs = await AuditInputPreparer.PrepareAsync(
            repositoryRoot, resolvedCorpus, onlyName, usePolicy, noFetch, resolvedAt, cancellationToken).ConfigureAwait(false);
        if (inputs is null)
        {
            return 2;
        }

        List<string> tempRoots = [];
        try
        {
            AuditResults results = await AuditLoopDriver.RunAsync(inputs, tempRoots, cancellationToken).ConfigureAwait(false);
            AuditDocument audit = AuditDocumentBuilder.Build(inputs, results);
            TreeWriteRefusal? writeRefusal = AuditDocumentBuilder.Write(audit, resolvedOutput, repositoryRoot);
            if (writeRefusal is not null)
            {
                await Console.Error.WriteLineAsync("Sy11a.Catalog: " + writeRefusal.Message, cancellationToken).ConfigureAwait(false);
                return 2;
            }
            AuditDocumentBuilder.PrintSummary(audit, resolvedOutput);
            return 0;
        }
        finally
        {
            if (!keep)
            {
                foreach (string tempRoot in tempRoots)
                {
                    RepositoryExtractor.DeleteTempRoot(tempRoot);
                }
            }
        }
    }
}
