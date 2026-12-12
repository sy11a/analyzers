using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// The --affected mode report assembly: resolves the change set, picks the
// affected projects, runs the SYA1xxx passes over the affected set, runs jscpd
// twice (R-040, R-041, R-042) and writes the report.
internal static class CheckAffectedRun
{
    public static async Task<int> RunAsync(
        LoadOutcome.Ok ok,
        ProjectGraph graph,
        IProjectEvaluation referenceReader,
        string? baseRefOverride,
        string repositoryRoot,
        string outputFullPath,
        string couplingLogText,
        JscpdPlatform platform,
        string executablePath,
        CancellationToken cancellationToken)
    {
        ChangeSet? resolved = await ResolveChangeSetAsync(repositoryRoot, baseRefOverride, outputFullPath, cancellationToken).ConfigureAwait(false);
        if (resolved is null)
        {
            return 2;
        }

        AffectedSelection selection = AffectedSelector.Select(repositoryRoot, resolved.ChangedFiles, graph);

        HashSet<string>? allowed = selection.Kind is AffectedKind.Projects or AffectedKind.Full
            ? BuildAllowedPaths(selection)
            : null;

        // A null set means the whole solution to the narrowed passes (SYA1001, SYA1002, SYA1004), so the Nothing
        // branch passes an empty set: no project is affected, none of them is checked (R-010). The whole-solution
        // passes (SYA1003 R-022, SYA1101-1103 R-025) still run; `allowed` stays null for the report sections (#1405).
        HashSet<string> narrowedPaths = allowed ?? [with(StringComparer.Ordinal)];
        RulePassesOutcome ruleOutcome = await CheckRulePassRunner.RunAsync(ok, graph, referenceReader, allowedProjectPaths: narrowedPaths, mode: "affected", repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (ruleOutcome.ErrorReport is not null)
        {
            return CheckReportWriter.Writer.WriteAndReport(ruleOutcome.ErrorReport, outputFullPath, repositoryRoot);
        }

        List<Finding> findings = [.. ruleOutcome.Findings!];
        CheckReportBuilder.AppendWarningNotes(findings, ok.Warnings);

        ChangedLines? changedLines;
        try
        {
            // Renames are detected (-M): a moved file contributes only its edited head lines, under its new path, to
            // SYA1201, the Type 3 advisory list and the structural candidates (#728). An unstaged plain mv is paired
            // too (#731); past diff.renameLimit and below git's 50% similarity the file stays WholeFile: fail-closed.
            changedLines = await GitChanges.GetChangedLinesPairingMovesAsync(repositoryRoot, resolved.BaseSha, "sy11a-arch-affected-", cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            _ = CheckReportWriter.Writer.WriteAndReport(CheckReportBuilder.GitFailureReport(ex), outputFullPath, repositoryRoot);
            return 2;
        }

        // --affected runs jscpd twice (R-040, R-041, R-042): once with `--baseline-from-ref`
        // for SYA1201 (the JSON's `isNew` is the truth), and once with `--max-gap-lines` for
        // the Type 3 advisory list. Both scan the same list of the solution's compiled .cs
        // files (R-040, #287; computed once here and shared by the two runs) and run from
        // the repository root, so nothing is ever written into the repository.
        IReadOnlyList<string> jscpdSources = await JscpdSources.CollectAsync(ok.Solution.Solution, repositoryRoot, cancellationToken).ConfigureAwait(false);
        JscpdAffectedResult? jscpdResult = await RunJscpdAsync(repositoryRoot, jscpdSources, resolved.BaseRef, changedLines, platform, executablePath, outputFullPath, cancellationToken).ConfigureAwait(false);
        if (jscpdResult?.Succeeded is not true)
        {
            return 2;
        }

        findings.AddRange(jscpdResult.Sya1201Findings);
        CheckReportBuilder.SortDeterministic(findings);

        IReadOnlyList<StructuralCandidate> structuralCandidates = selection.Kind is AffectedKind.Nothing
            ? []
            : StructuralCandidates.Compute(ok.Solution, changedLines, repositoryRoot, cancellationToken);

        return FinalizeReport(ok, resolved, selection, graph, findings, allowed, ruleOutcome, jscpdResult!, structuralCandidates, repositoryRoot, outputFullPath, couplingLogText);
    }

    private static async Task<ChangeSet?> ResolveChangeSetAsync(string repositoryRoot, string? baseRefOverride, string outputFullPath, CancellationToken cancellationToken)
    {
        ChangeSet resolved;
        try
        {
            // #1372: the untracked output of an earlier run under the arch's
            // own artifacts root is not a change. No empty change set
            // short-circuit here (#1368 C3): the arch's nothing-affected
            // report still runs SYA1003 and SYA11xx over the whole solution
            // (SYA1001/1002/1004 are narrowed to no project, #1405) and
            // carries their SY-MANIFEST / SY-LOAD problems, so it cannot be
            // written before the workspace load.
            resolved = await GitChanges.GetAsync(repositoryRoot, baseRefOverride, CheckReportWriter.ToolName, cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException ex)
        {
            _ = CheckReportWriter.Writer.WriteAndReport(CheckReportBuilder.GitFailureReport(ex), outputFullPath, repositoryRoot);
            return null;
        }

        return resolved;
    }

    private static async Task<JscpdAffectedResult?> RunJscpdAsync(string repositoryRoot, IReadOnlyList<string> sources, string baseRef, ChangedLines changedLines, JscpdPlatform platform, string executablePath, string outputFullPath, CancellationToken cancellationToken)
    {
        JscpdAffectedResult jscpdResult = await JscpdPass.RunAffectedAsync(repositoryRoot, sources, baseRef, changedLines, platform, executablePath, cancellationToken).ConfigureAwait(false);
        if (jscpdResult.Succeeded)
        {
            return jscpdResult;
        }

        _ = CheckReportWriter.Writer.WriteAndReport(JscpdPass.JscpdToolFailureReport(jscpdResult.FailureMessage ?? "jscpd failed", mode: "affected"), outputFullPath, repositoryRoot);
        return null;
    }

    private static int FinalizeReport(
        LoadOutcome.Ok ok,
        ChangeSet resolved,
        AffectedSelection selection,
        ProjectGraph graph,
        List<Finding> findings,
        HashSet<string>? allowed,
        RulePassesOutcome ruleOutcome,
        JscpdAffectedResult jscpdResult,
        IReadOnlyList<StructuralCandidate> structuralCandidates,
        string repositoryRoot,
        string outputFullPath,
        string couplingLogText)
    {
        // The Nothing branch keeps its NothingAffected status (T02 review) only while
        // its findings are clean: the whole-solution passes (SYA1003 R-022, SYA1101-1103
        // R-025) run on every --affected run, so any finding they report above note level
        // (a warning too, as StatusOf counts) exits 1 here as it does on a non-empty
        // selection and on --full (#1405).
        CheckStatus findingsStatus = CheckReportBuilder.StatusOf(findings);
        CheckStatus status = selection.Kind is AffectedKind.Nothing && findingsStatus is CheckStatus.Clean
            ? CheckStatus.NothingAffected
            : findingsStatus;
        string? fullReason = selection.Kind is AffectedKind.Full ? selection.FullReason : null;
        IReadOnlyList<RunProject>? selectedProjects = selection.Kind is AffectedKind.Nothing
            ? null
            : CheckReportBuilder.ToRunProjects(selection, graph);

        CheckReport report = CheckReportBuilder.Build(status, findings, "affected", resolved, selectedProjects, fullReason);

        string reportSections = allowed is null
            ? string.Empty
            : ReportSectionsBuilder.BuildAffected(
                ok.Solution,
                repositoryRoot,
                ruleOutcome.Context!.Manifest.Modules,
                allowed,
                couplingLogText,
                jscpdResult.AdvisoryClones,
                structuralCandidates,
                notesHeadingAlreadyEmitted: CheckReportBuilder.HasNote(findings),
                CancellationToken.None);
        return CheckReportWriter.Writer.WriteAndReport(report, outputFullPath, repositoryRoot, reportSections);
    }

    private static HashSet<string> BuildAllowedPaths(AffectedSelection selection)
    {
        HashSet<string> paths = [with(StringComparer.Ordinal)];
        foreach (SelectedProject project in selection.Projects)
        {
            _ = paths.Add(ProcessHelpers.NormalizeFullPath(project.FullPath));
        }

        return paths;
    }
}