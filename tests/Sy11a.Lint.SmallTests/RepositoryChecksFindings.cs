using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Runs <see cref="RepositoryChecks.ScanAll"/> over one project and returns the findings of one rule, in report order,
/// as the repository-check rows compare them.
/// </summary>
internal static class RepositoryChecksFindings
{
    public static List<(string Message, string Path, int Line, int Column)> Of(CheckState state, CompiledProject project, string ruleId)
    {
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups = [];

        RepositoryChecks.ScanAll(state, [project], groups);

        return [.. groups.Values
            .Where(a => string.Equals(a.RuleId, ruleId, StringComparison.Ordinal))
            .Select(a => (a.Message, a.Path, a.StartLine, a.StartColumn)),];
    }
}
