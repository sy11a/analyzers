namespace Sy11a.Catalog.Cli;

internal sealed record AuditInputs(
    string RepositoryRoot,
    CatalogDocument Catalog,
    IReadOnlyList<string> AnalyzerPaths,
    HashSet<string> AuditFileNames,
    List<CorpusRepositoryEntry> Repositories,
    bool UsePolicy,
    bool NoFetch,
    IReadOnlyDictionary<string, string>? AtShas)
{
    public IReadOnlyList<string> RuleIds { get; } = BuildRuleIds(Catalog);

    public string SdkVersion { get; } = ExtractSdkVersion(Catalog);

    private static List<string> BuildRuleIds(CatalogDocument catalog)
    {
        List<string> ids = [with(catalog.Rules.Count)];
        foreach (RuleCatalogEntry rule in catalog.Rules)
        {
            ids.Add(rule.Id);
        }
        return ids;
    }

    private static string ExtractSdkVersion(CatalogDocument catalog)
    {
        return catalog.Sources is null
            ? "0.0.0"
            : catalog.Sources
                .Where(s => s.Package is "SDK NetAnalyzers")
                .Select(s => s.Version)
                .FirstOrDefault() ?? "0.0.0";
    }
}