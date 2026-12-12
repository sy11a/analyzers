using Sy11a.Catalog.Analysis;

namespace Sy11a.Catalog.Cli;

// The paths the catalog's commands share: a path the command line
// names or the catalog's own default, made absolute against the
// repository root when it arrives relative; and the in-tree probe
// project the analyzer list comes from.
internal static class CatalogPaths
{
    internal static string RootAgainstRepository(string repositoryRoot, string path)
    {
        return Path.IsPathFullyQualified(path)
            ? path
            : Path.GetFullPath(Path.Combine(repositoryRoot, path));
    }

    // The probe project the analyzer list comes from: the path the
    // analysis layer names, and the refusal when the project is not
    // there — the same words for both commands that read it.
    internal static async Task<bool> RequireProbeProjectAsync(string repositoryRoot)
    {
        string probeProjectPath = AnalyzerListProbe.ProbeProjectPath(repositoryRoot);
        if (File.Exists(probeProjectPath))
        {
            return true;
        }
        await Console.Error.WriteLineAsync($"Sy11a.Catalog: probe project not found at '{probeProjectPath}'.", CancellationToken.None).ConfigureAwait(false);
        return false;
    }
}
