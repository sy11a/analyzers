using System.Diagnostics;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Shared helpers for the on-demand queries (`similar`, `refs`,
// `rules`): the resolver's Unknown / Ambiguous error wording, the
// `TouchedSet` build failure wording, the single-section query
// document, and the `T:` doc-id filter for the reuse walk.
internal static class QueryHelpers
{
    // Print the resolver's wording for an Unknown or Ambiguous outcome.
    // Returns the exit code (1 for either error case). The caller must
    // not pass `Resolved`; doing so is a contract violation and is
    // treated as unreachable.
    public static async Task<int> PrintResolverErrorAsync(SymbolOutcome outcome)
    {
        switch (outcome)
        {
            case SymbolOutcome.Unknown unknown:
                {
                    await Console.Error.WriteLineAsync($"sy11a-arch: unknown symbol {unknown.Argument}", CancellationToken.None).ConfigureAwait(false);
                    return 1;
                }

            case SymbolOutcome.Ambiguous ambiguous:
                {
                    await Console.Error.WriteLineAsync($"sy11a-arch: ambiguous symbol {ambiguous.Argument}", CancellationToken.None).ConfigureAwait(false);
                    foreach (string id in ambiguous.CandidateIds)
                    {
                        await Console.Error.WriteLineAsync(id, CancellationToken.None).ConfigureAwait(false);
                    }

                    return 1;
                }
        }

        throw new UnreachableException($"PrintResolverErrorAsync called with {outcome?.GetType().Name ?? "null"} (must be Unknown or Ambiguous).");
    }

    // Print the wording and the optional hint of a `TouchedSet` build
    // failure. Returns the exit code (2). Shared between `pack` and
    // `similar`, where the same builder can fail the same way (a file
    // argument that is not a Document of the loaded solution, a path
    // that resolves to no namespace, ...). The caller must not pass
    // `Ok`; doing so is a contract violation.
    public static async Task<int> PrintBuildFailureAsync(BuildOutcome outcome)
    {
        if (outcome is not BuildOutcome.Failure failure)
        {
            throw new UnreachableException($"PrintBuildFailureAsync called with {outcome?.GetType().Name ?? "null"} (must be Failure).");
        }

        await Console.Error.WriteLineAsync(failure.Message, CancellationToken.None).ConfigureAwait(false);
        if (failure.Hint is not null)
        {
            await Console.Error.WriteLineAsync(failure.Hint, CancellationToken.None).ConfigureAwait(false);
        }

        return 2;
    }

    // A query is one header line, one section, no budget. The pack's
    // header (`PackHeader.Format`) and renderer (`PackRenderer`) are the
    // same, the same Markdown format as the budgeted pack; only the
    // `budget none` line and the single-section list differ.
    // `profileMode` adds the ` | profile` header part the 0006 commands
    // print in profile mode (R-050); `false` keeps the header
    // byte-identical to today.
    public static string RenderQuery(PackSection section, bool profileMode)
    {
        ArgumentNullException.ThrowIfNull(section);

        PackDocument document = new(
            Header: PackHeader.Format(
                budgetTokens: null,
                EmbeddedPackageVersion.PackageVersion,
                JscpdPolicy.Version,
                profileMode),
            Sections:
            [
                section,
            ]);

        return PackRenderer.Render(document, budgetTokens: null);
    }

    // The reuse walk keys on `T:` doc ids only: a namespace-only
    // argument has no touched types, so the section is empty and the
    // heading is suppressed by `PackRenderer`. Shared between the
    // pack's `PackOutput` and the on-demand `similar` command (case 0005
    // R-002 item 3, R-005).
    public static IReadOnlyList<string> RootTypeIds(TouchedSet touched)
    {
        ArgumentNullException.ThrowIfNull(touched);

        List<string> result = [];
        foreach (string id in touched.TouchedSymbolIds)
        {
            if (id.StartsWith("T:", StringComparison.Ordinal))
            {
                result.Add(id);
            }
        }

        return result;
    }
}