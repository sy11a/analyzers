using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The CLI inputs `sy11a-test mutate` gathers before the survivor
// selection runs (case 0002 M4, R-090, R-093). The HEAD SHA comes
// from git; the manifest's modules come from architecture.yaml.
internal static class MutateInputs
{
    // Resolves the HEAD SHA the JSON's `head` field carries (R-090). A
    // git failure writes one labelled stderr line and returns null.
    public static async Task<string?> ResolveHeadShaAsync(
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        try
        {
            string head = await GitChanges.RunGitAsync(repositoryRoot, ["rev-parse", "HEAD"], hint: string.Empty, tempIndex: null, cancellationToken).ConfigureAwait(false);
            return head.Trim();
        }
        catch (AffectedException ex)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync($"sy11a-test: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }

    // Loads `architecture.yaml` from the repository root (R-093). A
    // missing file, I/O error, parse failure or empty manifest is `[]`.
    public static IReadOnlyList<ManifestModule> LoadManifestModules(string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string manifestPath = Path.Combine(repositoryRoot, "architecture.yaml");
        if (!File.Exists(manifestPath))
        {
            return [];
        }

        string text;
        try
        {
            text = File.ReadAllText(manifestPath);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }

        ManifestParseResult parsed = ManifestParser.Parse(manifestPath, SourceText.From(text));
        if (!parsed.Success || parsed.Manifest is null)
        {
            return [];
        }

        return [.. parsed.Manifest.Modules];
    }
}
