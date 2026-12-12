using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// The order of the findings in the report (R-002, case 0009): the reference
// of the report says the results are sorted by rule ID, then path, then line,
// so two runs on the same code give the same file apart from timestamps. The
// column breaks the tie between two findings of one line, the end position
// and the message break the remaining ties, so the order does not depend on
// the order in which the rules ran.
internal static class FindingOrder
{
    public static IReadOnlyList<Finding> Sort(IEnumerable<Finding> findings)
    {
        return [.. findings
            .OrderBy(static finding => finding.RuleId, StringComparer.Ordinal)
            .ThenBy(static finding => finding.Path, StringComparer.Ordinal)
            .ThenBy(static finding => finding.StartLine)
            .ThenBy(static finding => finding.StartColumn)
            .ThenBy(static finding => finding.EndLine)
            .ThenBy(static finding => finding.EndColumn)
            .ThenBy(static finding => finding.Message, StringComparer.Ordinal),];
    }
}
