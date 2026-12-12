using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// Builds the CheckReport instance the run writes to SARIF/Markdown. The build is
// pure (no I/O, no paths), so the same factory feeds every mode (policy, full,
// affected) and every failure path (tool failure, git failure).
internal static class CheckReportBuilder
{
    public static CheckReport Build(
        CheckStatus status,
        IReadOnlyList<Finding> findings,
        string mode,
        ChangeSet? resolved = null,
        IReadOnlyList<RunProject>? selectedProjects = null,
        string? fullReason = null)
    {
        CheckRunInfo run = new(
            mode,
            resolved?.BaseRef,
            resolved?.BaseSha,
            resolved?.ChangedFiles,
            fullReason,
            selectedProjects,
            BuildSeconds: null);
        return new CheckReport(
            status,
            CheckExitCodes.For(status),
            RulesForFindings(findings),
            findings,
            Array.Empty<ToolProblem>(),
            Array.Empty<string>(),
            run);
    }

    public static CheckReport GitFailureReport(AffectedException ex)
    {
        CheckReport report = Build(CheckStatus.Error, Array.Empty<Finding>(), mode: "affected");
        return report with { Problems = [new ToolProblem(ex.ProblemIdOr("SY-GIT"), ex.Message)] };
    }

    // `ruleId` is the problem's id: SY-LOAD by default, SY-SANDBOX when the
    // load's restore sandbox or build-host pin refused the run (#1369).
    public static CheckReport ToolFailureReport(string reason, string mode, string ruleId = "SY-LOAD")
    {
        CheckReport report = Build(CheckStatus.Error, Array.Empty<Finding>(), mode);
        return report with { Problems = [new ToolProblem(ruleId, reason)] };
    }

    public static CheckStatus StatusOf(IReadOnlyList<Finding> findings)
    {
        bool hasErrors = findings.Any(f => !string.Equals(f.Level, "note", StringComparison.Ordinal));
        return hasErrors ? CheckStatus.Findings : CheckStatus.Clean;
    }

    // Mirror of MarkdownReport.IsNote (Gate is read-only here): when at least
    // one note is present, MarkdownReport.Render will write `## Report only
    // (does not fail the gate)` before our Markdown is appended, so the
    // section rendering must not repeat the heading.
    public static bool HasNote(IReadOnlyList<Finding> findings)
    {
        foreach (Finding finding in findings)
        {
            if (string.Equals(finding.Level, "note", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static void SortDeterministic(List<Finding> findings)
    {
        findings.Sort(static (left, right) =>
        {
            int byRule = string.CompareOrdinal(left.RuleId, right.RuleId);
            if (byRule is not 0)
            {
                return byRule;
            }

            int byPath = string.CompareOrdinal(left.Path, right.Path);
            if (byPath is not 0)
            {
                return byPath;
            }

            int byStartLine = left.StartLine.CompareTo(right.StartLine);
            if (byStartLine is not 0)
            {
                return byStartLine;
            }

            int byStartColumn = left.StartColumn.CompareTo(right.StartColumn);
            if (byStartColumn is not 0)
            {
                return byStartColumn;
            }

            return string.CompareOrdinal(left.Message, right.Message);
        });
    }

    public static void AppendWarningNotes(List<Finding> findings, IReadOnlyList<LoadDiagnostic> warnings)
    {
        // Decision 7 (plan 0004): workspace warnings are notes; they never
        // change the run's status or exit code, they ride on the report.
        // #1355: a warning Roslyn raised for one project lists that project.
        foreach (LoadDiagnostic warning in warnings)
        {
            findings.Add(new Finding(
                RuleId: "SY-LOAD-WARN",
                Level: "note",
                Message: warning.Message,
                Path: string.Empty,
                StartLine: 0,
                StartColumn: 0,
                EndLine: 0,
                EndColumn: 0,
                Projects: string.IsNullOrEmpty(warning.Project) ? Array.Empty<string>() : [warning.Project],
                TargetFrameworks: Array.Empty<string>()));
        }
    }

    public static IReadOnlyList<RunProject> ToRunProjects(AffectedSelection selection, ProjectGraph graph)
    {
        if (selection.Kind is AffectedKind.Nothing)
        {
            return Array.Empty<RunProject>();
        }

        if (selection.Kind is AffectedKind.Full)
        {
            List<RunProject> full = [];
            foreach (string path in graph.Projects.Order(StringComparer.Ordinal))
            {
                full.Add(new RunProject(Path.GetFileNameWithoutExtension(path), path, "full", Via: null));
            }

            return full;
        }

        return [.. selection.Projects
            .OrderBy(static p => p.FullPath, StringComparer.Ordinal)
            .Select(static p => new RunProject(p.Name, p.FullPath,
                p.Reason is SelectionReason.Changed ? "changed" : "dependent",
                p.Via)),];
    }

    // The rules the report names, through the one selection every rule
    // table shares (`RuleInfo.FiredIn`, #914).
    private static IReadOnlyList<RuleInfo> RulesForFindings(IReadOnlyList<Finding> findings)
        => RuleInfo.FiredIn(RuleInfoTable.Rules, findings);
}