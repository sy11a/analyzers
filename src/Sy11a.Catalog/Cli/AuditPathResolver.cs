namespace Sy11a.Catalog.Cli;

// Resolves the three run-time paths the audit command takes from the command
// line: the corpus file (default `<repo>/catalog/corpus.json`), the optional
// --at snapshot file, and the output file (default `<repo>/catalog/audit.json`
// or `<repo>/catalog/audit-policy.json` when --use-policy is set).
internal static class AuditPathResolver
{
    public static async Task<string?> ResolveCorpusPathAsync(string repositoryRoot, string? corpusPath)
    {
        corpusPath = CatalogPaths.RootAgainstRepository(repositoryRoot, corpusPath ?? Path.Combine(repositoryRoot, "catalog", "corpus.json"));
        if (!File.Exists(corpusPath))
        {
            await Console.Error.WriteLineAsync($"Sy11a.Catalog: corpus file not found at '{corpusPath}'.", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        return corpusPath;
    }

    public static string ResolveOutputPath(string repositoryRoot, string? outputPath, bool usePolicy)
        => CatalogPaths.RootAgainstRepository(repositoryRoot, outputPath ?? Path.Combine(repositoryRoot, "catalog", usePolicy ? "audit-policy.json" : "audit.json"));

    public static async Task<string?> ResolveAtPathAsync(string repositoryRoot, string? atPath)
    {
        if (atPath is null)
        {
            return null;
        }
        atPath = CatalogPaths.RootAgainstRepository(repositoryRoot, atPath);
        if (!File.Exists(atPath))
        {
            await Console.Error.WriteLineAsync($"Sy11a.Catalog: --at file not found at '{atPath}'.", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        return atPath;
    }
}