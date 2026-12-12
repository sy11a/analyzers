namespace Sy11a.Catalog.Cli;

internal static class RepositoryCopyRootAccessor
{
    private static readonly Dictionary<string, string> _map = [with(StringComparer.Ordinal)];

    public static void Register(string repository, string copyRoot) => _map[repository] = copyRoot;

    public static string GetCopyRoot(string repository) => _map.TryGetValue(repository, out string? root) ? root : string.Empty;
}