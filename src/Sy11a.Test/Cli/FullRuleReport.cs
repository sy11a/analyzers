using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// Builds the report-only section that lists R-080 / R-081 / R-082
// violations over all code (#345). Called only in `check --full`, after
// the tests ran, only when at least one test project ran (the same
// condition the pyramid / small-candidates / slowest sections have).
// Reuses `CoverageReportReader.Evaluate` (R-080) and
// `MethodRiskReport.Evaluate` (R-081 / R-082) with their OWN
// `List<Finding>` and `List<ToolProblem>`; the run's findings and
// problems stay unchanged. Each rule's findings are listed in a sub-
// table, sorted ordinally by path then line then rule message, capped at
// `TestPolicy.FullRuleReportCount` rows with a total line, or `None.`
// when the rule flags nothing. Under `--no-build` no Csc evidence is on
// disk, so the R-080 table is not measurable at all: it says it is not
// checked in place (the established reason) instead of rendering `None.`
// from an empty changed-lines map (#1079). The R-081 / R-082 tables say
// the same when their run did not check the rules (#1079): under
// `--no-build` (no compiler inputs, no method to judge) and under a
// `--tiers` filter that left a selected project out (the coverage was
// measured on a part of the selection, so a verdict would not be the
// verdict of the full run) each table shows the established
// `Not checked: ...` line with the reason instead of one computed from
// nothing or from a partial measurement. The decision is
// `MethodRiskReport.NotChecked`, the one list the report's
// `## Not checked` section carries too. The R-082 `note`-level findings
// (R-087, projects without a small test project) are listed alongside the
// errors and carry their existing "report only" suffix in the message,
// so the reader can tell them apart. The tool problems of this pass
// are listed as plain lines under the section, never as the run's
// tool problems. Invariant culture, `|` escaped as `\|`, repo-relative
// paths with `/`, deterministic.
internal static class FullRuleReport
{
    // The R-080 / R-081 / R-082 rule ids the evaluators emit. Listed in
    // the order the section renders them.
    private static readonly (string Rule, string Id)[] _ruleOrder =
    [
        ("R-080", "SYT-COVERAGE"),
        ("R-081", "SYT-CRAP"),
        ("R-082", "SYT-COMPLEX"),
    ];

    public static string Build(
        IReadOnlyList<TestProject> testProjects,
        IReadOnlyList<ProjectRun> projectRuns,
        CscEvidenceIndex evidence,
        ProjectGraph graph,
        string tempRoot,
        string repositoryRoot,
        bool noBuild,
        TestTierFilter? tiers,
        bool tierFilterExcludesProjects,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(testProjects);
        ArgumentNullException.ThrowIfNull(projectRuns);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(tempRoot);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        // The pyramid, the small-candidates list and the slowest tests
        // are report only when at least one test project ran; the new
        // section follows the same condition.
        if (projectRuns.Count is 0)
        {
            return string.Empty;
        }

        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        // The tier facts of the section and the one decision they make: the
        // R-081 / R-082 rules are checked only when the list is empty, so
        // the bodies of the tables and the report's `## Not checked`
        // section cannot disagree (#1079).
        RuleFacts facts = new(noBuild, tiers, tierFilterExcludesProjects);
        Dictionary<string, string> methodRiskNotes = facts.Notes();

        // Under `--no-build` no Csc evidence is on disk, so the R-080 table
        // is not measurable: it says it is not checked instead of reading
        // `None.` from an empty changed-lines map (#1079).
        string? coverageNotChecked = noBuild ? $"Not checked: {MethodRiskReport.NoBuildReason}." : null;

        AffectedRunInputs inputs;
        try
        {
            inputs = AffectedRunInputsBuilder.BuildForFull(
                graph, evidence, tempRoot, repositoryRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add(new ToolProblem("SYT-RUN", $"could not read full rule inputs: {ex.Message}"));
            return Render(findings, problems, coverageNotChecked, methodRiskNotes);
        }

        EvaluateCoverage(testProjects, projectRuns, inputs, repositoryRoot, findings, problems, coverageNotChecked is null);
        EvaluateMethodRisk(facts, inputs, projectRuns, evidence, repositoryRoot, findings, problems, cancellationToken);

        return Render(findings, problems, coverageNotChecked, methodRiskNotes);
    }

    // The R-080 table of the section: the changed-lines coverage over all
    // the code. It is measurable only when there is build evidence to read
    // the changed-lines map from (#1079); without it the table says it is
    // not checked instead of rendering `None.` from an empty map.
    private static void EvaluateCoverage(
        IReadOnlyList<TestProject> testProjects,
        IReadOnlyList<ProjectRun> projectRuns,
        AffectedRunInputs inputs,
        string repositoryRoot,
        List<Finding> findings,
        List<ToolProblem> problems,
        bool measurable)
    {
        if (!measurable)
        {
            return;
        }

        IReadOnlyList<string> runDirectories = [.. projectRuns.Select(static r => r.ResultsDirectory)];
        CoverageReportReader.Evaluate(
            runDirectories, repositoryRoot, inputs.Changes.ChangedLines, testProjects,
            inputs.Changes.HeadProjectFiles, inputs.SolutionProjectDirectories, findings, problems);
    }

    // The R-081 / R-082 bodies of the section: judged only when the run
    // checked the rules (#1079). The same facts that name the rules as not
    // checked keep their tables free of findings, so the section says what
    // the report's `## Not checked` section says.
    private static void EvaluateMethodRisk(
        RuleFacts facts,
        AffectedRunInputs inputs,
        IReadOnlyList<ProjectRun> projectRuns,
        CscEvidenceIndex evidence,
        string repositoryRoot,
        List<Finding> findings,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
    {
        if (facts.NotChecked.Count is not 0)
        {
            return;
        }

        MethodRiskReport.Evaluate(
            inputs, projectRuns, evidence, repositoryRoot, findings, problems, cancellationToken,
            facts.NoBuild, facts.Tiers, facts.TierFilterExcludesProjects);
    }

    // The tier facts of the section (#1079) and the one decision they make:
    // the `MethodRiskReport.NotChecked` list, the same one the report's
    // `## Not checked` section carries. The notes of the tables come from
    // it, and the R-081 / R-082 bodies are judged only when it is empty -
    // one list, so the bodies and the note cannot disagree.
    private sealed record RuleFacts(bool NoBuild, TestTierFilter? Tiers, bool TierFilterExcludesProjects)
    {
        public IReadOnlyList<NotCheckedRule> NotChecked =>
            MethodRiskReport.NotChecked(NoBuild, Tiers, TierFilterExcludesProjects);

        // The notes of the section's tables: each reason wrapped in the
        // established `Not checked: ...` wording of the R-080 line, keyed by
        // the rule id the tables render.
        public Dictionary<string, string> Notes()
        {
            Dictionary<string, string> notes = [with(global::System.StringComparer.Ordinal)];
            foreach (NotCheckedRule rule in NotChecked)
            {
                notes[rule.RuleId] = $"Not checked: {rule.Reason}.";
            }

            return notes;
        }
    }

    private static string Render(
        IReadOnlyList<Finding> findings,
        IReadOnlyList<ToolProblem> problems,
        string? coverageNotChecked,
        IReadOnlyDictionary<string, string> methodRiskNotes)
    {
        StringBuilder sb = new();
        _ = sb.AppendLine();
        _ = sb.AppendLine("## R-080 to R-082 over all code (report only)");
        _ = sb.AppendLine("Old violations in untouched code, surfaced for review and the nightly report. Never a gate failure.");
        _ = sb.AppendLine();

        foreach ((string rule, string id) in _ruleOrder)
        {
            string? notCheckedNote = rule is "R-080"
                ? coverageNotChecked
                : methodRiskNotes.GetValueOrDefault(id);
            AppendRuleTable(sb, rule, id, findings, notCheckedNote);
        }

        AppendProblems(sb, problems);

        return sb.ToString();
    }

    // One sub-table per rule. Findings are filtered by rule id, sorted
    // ordinally by path / line / message, capped at
    // TestPolicy.FullRuleReportCount rows, with a `Showing N of M.`
    // total line. An empty rule says `None.` and skips the table - or the
    // `notCheckedNote` when the rule was not measurable at all (the R-080
    // table under `--no-build`; the R-081 / R-082 tables under `--no-build`
    // or under a tier filter that left a selected project out, #1079): the
    // note replaces `None.`, so no clean-looking answer is computed from
    // nothing or from a partial measurement. A checked rule with findings
    // keeps its rows whatever the other rules' notes are.
    private static void AppendRuleTable(StringBuilder sb, string ruleName, string ruleId, IReadOnlyList<Finding> findings, string? notCheckedNote = null)
    {
        List<Finding> matching = [];
        foreach (Finding finding in findings)
        {
            if (string.Equals(finding.RuleId, ruleId, StringComparison.Ordinal))
            {
                matching.Add(finding);
            }
        }

        matching.Sort(static (a, b) =>
        {
            int path = string.CompareOrdinal(a.Path, b.Path);
            if (path is not 0)
            {
                return path;
            }

            int line = a.StartLine.CompareTo(b.StartLine);
            if (line is not 0)
            {
                return line;
            }

            return string.CompareOrdinal(a.Message, b.Message);
        });

        _ = sb.Append("### ");
        _ = sb.AppendLine(ruleName);
        _ = sb.AppendLine();

        if (matching.Count is 0)
        {
            _ = sb.AppendLine(notCheckedNote ?? "None.");
            _ = sb.AppendLine();
            return;
        }

        int total = matching.Count;
        int shown = total < TestPolicy.FullRuleReportCount ? total : TestPolicy.FullRuleReportCount;
        _ = sb.AppendLine("| Path | Line | Message |");
        _ = sb.AppendLine("|---|---|---|");
        for (int i = 0; i < shown; i++)
        {
            Finding finding = matching[i];
            MarkdownTable.AppendRow(
                sb,
                MarkdownTable.EscapeCell(finding.Path),
                finding.StartLine.ToString(CultureInfo.InvariantCulture),
                MarkdownTable.EscapeCell(finding.Message));
        }

        _ = sb.AppendLine();
        _ = sb.Append(CultureInfo.InvariantCulture, $"Showing {shown.ToString(CultureInfo.InvariantCulture)} of {total.ToString(CultureInfo.InvariantCulture)}.");
        _ = sb.AppendLine();
    }

    // The tool problems the report-only evaluation added (e.g. missing
    // Csc evidence, malformed Cobertura). Listed as plain lines so they
    // read as evidence of the section's own gaps, not as the run's
    // tool problems (those still come from `CheckReportWriter`).
    private static void AppendProblems(StringBuilder sb, IReadOnlyList<ToolProblem> problems)
    {
        if (problems.Count is 0)
        {
            return;
        }

        List<ToolProblem> sorted = [.. problems];
        sorted.Sort(static (a, b) =>
        {
            int id = string.CompareOrdinal(a.Id, b.Id);
            return id is not 0 ? id : string.CompareOrdinal(a.Message, b.Message);
        });

        _ = sb.AppendLine();
        _ = sb.AppendLine("Tool problems of this pass:");
        _ = sb.AppendLine();
        foreach (ToolProblem problem in sorted)
        {
            _ = sb.AppendFormat(CultureInfo.InvariantCulture, "- {0}: {1}", problem.Id, problem.Message);
            _ = sb.AppendLine();
        }
    }
}