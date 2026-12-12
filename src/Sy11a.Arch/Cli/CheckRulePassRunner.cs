using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// Loads the manifest, runs the six SYA1xxx passes, sorts the findings
// deterministically (rule id, path, line, column, message; ordinal).
// On success `Findings` is non-null and `ErrorReport` is null; on a manifest problem (missing file, parse failure) the
// helper returns an `ErrorReport` with status Error, exit code 2 and a single
// `SY-MANIFEST` tool problem and the caller writes it. Exactly one of the two is set.
//
// The successful outcome also carries the `RulePassContext` (the loaded
// solution, the parsed manifest and the rule engine) so the report
// sections (case 0004 R-011, R-031, R-056, plan Shape 8) have the same
// engine and uses the SYA rules used; this keeps one definition of a use
// and a debt target (Shape 3). `Uses` is the cross-namespace use set that
// feeds the diagram renderer (the same shape `UseCollector` records).
internal static class CheckRulePassRunner
{
    // The passes are the run's `rules` phase (#1368 C8, a stderr line only).
    public static Task<RulePassesOutcome> RunAsync(
        LoadOutcome.Ok ok,
        ProjectGraph graph,
        IProjectEvaluation referenceReader,
        HashSet<string>? allowedProjectPaths,
        string mode,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(PhaseTiming.Time(
            "rules",
            () => Run(ok, graph, referenceReader, allowedProjectPaths, mode, repositoryRoot, cancellationToken)));
    }

    private static RulePassesOutcome Run(
        LoadOutcome.Ok ok,
        ProjectGraph graph,
        IProjectEvaluation referenceReader,
        HashSet<string>? allowedProjectPaths,
        string mode,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        // The caller is already async; no need for an extra Task.Run.
        RulePasses.RunWithContext(ok, graph, referenceReader, allowedProjectPaths, repositoryRoot, findings, problems, out RulePassContext? context, cancellationToken);

        if (problems.Count > 0)
        {
            CheckReport report = CheckReportBuilder.Build(CheckStatus.Error, Array.Empty<Finding>(), mode) with { Problems = [.. problems] };
            return RulePassesOutcome.Failure(report);
        }

        CheckReportBuilder.SortDeterministic(findings);
        UseCollection uses = UseCollector.Gather(context!.Loaded, cancellationToken);
        return RulePassesOutcome.Success(findings, uses, context);
    }
}
