using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The selection step of an affected `check` run (#1126, #1196), synchronous, kept out of
// `CheckCommand` so the command stays below the coupling ceiling: the narrowed selection, the untested findings, and the
// report of the early exit when nothing is runnable.
internal static class AffectedRunPlanner
{
    // The selection step of an affected run (#1126, #1196): the untested
    // findings of today's selection, the narrowed selection itself, and the
    // report of the early exit when the narrowing leaves nothing runnable.
    // The step is synchronous: it reads the graph and the facts and writes
    // at most one report, and the run that follows it is the asynchronous
    // part.
    internal static AffectedRunPlan Plan(
        AffectedContext context,
        AffectedSelection selection,
        ProjectGraph graph,
        string tempRoot,
        string outputFullPath,
        string repositoryRoot)
    {
        List<ToolProblem> problems = [];
        List<Finding> untested = UntestedFindings.For(CommonSteps.GraphDirectoryOf(tempRoot), repositoryRoot, AffectedProductionLimit(selection));

        // The selection step applies the policy-only narrowing (#1126) and the
        // analyzer-edge narrowing (#1196): they narrow today's selection, and a
        // narrowing that would empty it keeps today's selection (the narrowing
        // may only narrow: a policy change that skipped every test that reads
        // it would be a silent bypass - the run would report nothing and exit
        // clean).
        AffectedTestSelection selected = CommonSteps.SelectAffectedTestProjects(
            TestFactsReader.Read(CommonSteps.GraphDirectoryOf(tempRoot)), selection, repositoryRoot, problems,
            context.ChangeSet.ChangedFiles, graph, CommonSteps.GraphDirectoryOf(tempRoot));
        if (problems.Count > 0 || selected.TestProjects.Count is 0)
        {
            // Something was affected, but the selection has no runnable test
            // project: the report carries the facts/tool problems (if any) and
            // nothing runs. The deleted tests (R-073) and the SYT-UNTESTED scan
            // ride along: an affected production project with no test project
            // referencing it is exactly the untested case and must not vanish
            // on this early-return path. The policy-only line (#1126) rides
            // along too.
            int reported = WriteNoRunnableSelectionReport(context, selected, problems, untested, outputFullPath, repositoryRoot);
            return new AffectedRunPlan(selected, problems, untested, ReportedExitCode: reported);
        }

        return new AffectedRunPlan(selected, problems, untested, ReportedExitCode: null);
    }

    // The final report of an affected run whose selection has no runnable
    // test project: the facts/tool problems (if any) and the notes ride
    // along, and nothing runs.
    private static int WriteNoRunnableSelectionReport(
        AffectedContext context,
        AffectedTestSelection selected,
        List<ToolProblem> problems,
        List<Finding> untested,
        string outputFullPath,
        string repositoryRoot)
    {
        return CheckReportWriter.WriteFinalReport("affected", context.ChangeSet, selected.FullReason, selected.SelectedRunProjects,
            [.. context.TestChanges.ToFindings(), .. untested], problems, nothingAffected: false, buildSeconds: null, outputFullPath, repositoryRoot,
            selected.PolicyOnlyNote ?? string.Empty);
    }

    // Builds the limitTo set for the SYT-UNTESTED scan in affected mode:
    // the projects the selection actually targets, normalised the same way
    // the graph reader does so the strings compare ordinally against the
    // graph's project paths. A `Full` selection has no per-project list,
    // so the helper returns null and the scan walks every production
    // project (the same shape the affected-mode `select -1` case uses).
    private static IReadOnlySet<string>? AffectedProductionLimit(AffectedSelection selection)
    {
        if (selection.Kind is AffectedKind.Full)
        {
            return null;
        }

        HashSet<string> limit = [with(StringComparer.Ordinal)];
        foreach (SelectedProject project in selection.Projects)
        {
            _ = limit.Add(PathHelper.NormalizeAbsolute(project.FullPath));
        }

        return limit;
    }
}
