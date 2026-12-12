using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// The --full mode report assembly: runs the six SYA1xxx passes over the whole
// solution, runs jscpd once (without `--baseline-from-ref`) over the solution's
// compiled .cs files for the Type 1/2 clone list, and writes the report (case
// 0004 R-011, R-031, R-040). Every Type 1/2 clone is collected for the report
// section; nothing is reported as SYA1201 (R-011, R-040).
internal static class CheckFullRun
{
    public static async Task<int> RunAsync(
        LoadOutcome.Ok ok,
        ProjectGraph graph,
        IProjectEvaluation referenceReader,
        string repositoryRoot,
        string outputFullPath,
        string couplingLogText,
        JscpdPlatform platform,
        string executablePath,
        CancellationToken cancellationToken)
    {
        // Workspace warnings ride on the report as level="note" Findings so the
        // Markdown writer's "Report only (does not fail the gate)" section picks them up;
        // they never change the run's status or exit code.
        RulePassesOutcome outcome = await CheckRulePassRunner.RunAsync(ok, graph, referenceReader, allowedProjectPaths: null, mode: "full", repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (outcome.ErrorReport is not null)
        {
            return CheckReportWriter.Writer.WriteAndReport(outcome.ErrorReport, outputFullPath, repositoryRoot);
        }

        List<Finding> findings = [.. outcome.Findings!];
        CheckReportBuilder.AppendWarningNotes(findings, ok.Warnings);

        // One scan-list computation per check (R-040, #287): the .cs files the solution
        // compiles minus generated code, so jscpd never scans loose C# outside the
        // solution.
        IReadOnlyList<string> jscpdSources = await JscpdSources.CollectAsync(ok.Solution.Solution, repositoryRoot, cancellationToken).ConfigureAwait(false);
        JscpdRunResult jscpdResult = await JscpdPass.RunFullAsync(repositoryRoot, jscpdSources, platform, executablePath, cancellationToken).ConfigureAwait(false);
        if (!jscpdResult.Succeeded)
        {
            return CheckReportWriter.Writer.WriteAndReport(
                JscpdPass.JscpdToolFailureReport(jscpdResult.FailureMessage ?? "jscpd failed", mode: "full"),
                outputFullPath,
                repositoryRoot);
        }

        IReadOnlyList<CloneRow> clones = ClonePass.CollectFullList(jscpdResult.Report!, repositoryRoot);

        CheckStatus status = CheckReportBuilder.StatusOf(findings);
        CheckReport report = CheckReportBuilder.Build(status, findings, mode: "full");

        string reportSections = ReportSectionsBuilder.BuildFull(
            ok.Solution,
            repositoryRoot,
            outcome.Context!.Manifest.Modules,
            outcome.Uses!,
            outcome.Context!,
            couplingLogText,
            clones,
            CheckReportBuilder.HasNote(findings),
            cancellationToken);
        return CheckReportWriter.Writer.WriteAndReport(report, outputFullPath, repositoryRoot, reportSections);
    }
}