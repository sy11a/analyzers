namespace Sy11a.Gate;

// The one entry of a rule table — the rule table every gate's
// report shares (docs/reference/check-report.md): the id, the title
// the report shows, and the why / do / not the Markdown report quotes.
public sealed record RuleInfo(
    string Id,
    string Title,
    string? FullDescription,
    Uri? HelpUri,
    string? Why,
    string? Do,
    string? Not)
{
    // The rules the report names — the rule table every gate's report
    // shares (docs/reference/check-report.md): the entries of the table
    // whose id is the rule of at least one finding, in table order. A
    // run that found nothing names no rule.
    public static IReadOnlyList<RuleInfo> FiredIn(
        IReadOnlyList<RuleInfo> table, IReadOnlyCollection<Finding> findings)
    {
        HashSet<string> ids = new(findings.Select(static finding => finding.RuleId), StringComparer.Ordinal);
        return table.Where(rule => ids.Contains(rule.Id)).ToArray();
    }
}
