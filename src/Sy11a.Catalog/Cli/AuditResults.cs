namespace Sy11a.Catalog.Cli;

internal sealed record AuditResults(
    Dictionary<string, RuleState> RuleStates,
    Dictionary<string, List<AnalyzerFailureEntry>> AnalyzerFailures,
    Dictionary<string, RepositoryAudit> RepositoryAudits,
    List<string> TempRoots);