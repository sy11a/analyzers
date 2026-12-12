using System.Diagnostics;
using System.Globalization;

namespace Sy11a.Catalog.Cli;

// Drives the per-corpus-entry audit loop: keeps the cross-corpus rule state and
// analyzer-failure map alive across iterations, delegates each entry to the
// auditor, and prints the per-entry `audit: ...` progress output. The loop owns
// only the loop bookkeeping; the per-entry work lives in `AuditRepoAuditor`.
internal static class AuditLoopDriver
{
    public static async Task<AuditResults> RunAsync(AuditInputs inputs, List<string> tempRoots, CancellationToken cancellationToken)
    {
        Dictionary<string, RuleState> ruleStateById = [with(StringComparer.Ordinal)];
        foreach (RuleCatalogEntry rule in inputs.Catalog.Rules)
        {
            ruleStateById[rule.Id] = new RuleState(rule.Id, rule.Package);
        }
        HashSet<string> catalogIdSet = [with(StringComparer.Ordinal)];
        foreach (string id in inputs.RuleIds)
        {
            _ = catalogIdSet.Add(id);
        }

        Dictionary<string, List<AnalyzerFailureEntry>> crossRepoAnalyzerFailures = [with(StringComparer.Ordinal)];
        Dictionary<string, RepositoryAudit> repoAudits = [with(StringComparer.Ordinal)];

        foreach (CorpusRepositoryEntry entry in inputs.Repositories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Stopwatch stopwatch = Stopwatch.StartNew();
            AuditOneOutcome outcome = await AuditRepoAuditor.AuditOneAsync(
                entry,
                inputs,
                ruleStateById,
                crossRepoAnalyzerFailures,
                catalogIdSet,
                cancellationToken).ConfigureAwait(false);
            RepoAuditResult result = outcome.Result;
            string resolvedSha = outcome.ResolvedSha;
            stopwatch.Stop();

            if (!string.IsNullOrEmpty(result.TempRoot))
            {
                tempRoots.Add(result.TempRoot);
            }
            if (!string.IsNullOrEmpty(result.CopyRoot))
            {
                RepositoryCopyRootAccessor.Register(entry.Name!, result.CopyRoot);
            }

            Console.WriteLine(
                $"audit: {entry.Name}: ref={entry.Ref} sha={ShortSha(resolvedSha)}"
                + string.Create(CultureInfo.InvariantCulture, $" status={result.Status} projects={result.Projects}")
                + string.Create(CultureInfo.InvariantCulture, $" findings={result.FindingCount} seconds={stopwatch.Elapsed.TotalSeconds:F1}"));

            repoAudits[entry.Name!] = new RepositoryAudit(
                entry.Name!,
                entry.Ref!,
                resolvedSha,
                result.Status,
                result.Projects,
                result.RemovedSeverityLines,
                result.Errors);
        }

        return new AuditResults(ruleStateById, crossRepoAnalyzerFailures, repoAudits, tempRoots);
    }

    private static string ShortSha(string sha)
        => string.IsNullOrEmpty(sha) ? "-" : sha[..Math.Min(12, sha.Length)];
}