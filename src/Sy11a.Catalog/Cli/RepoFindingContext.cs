namespace Sy11a.Catalog.Cli;

internal sealed record RepoFindingContext(
    string RepositoryName,
    string CopyRootPrefix,
    Dictionary<string, RuleState> RuleStates,
    Dictionary<string, List<AnalyzerFailureEntry>> AnalyzerFailures,
    HashSet<LocationKey> HitLocations,
    HashSet<LocationKey> SuppressedLocations,
    HashSet<string> CatalogIds,
    List<string> Errors);