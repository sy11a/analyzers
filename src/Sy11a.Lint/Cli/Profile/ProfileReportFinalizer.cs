using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Verdicts;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// The report finalisation half of a profile run (case 0006 step 7 + round 11 +
// step 4 plan item 16): building the PolicySeverityLookup, the verdict pass,
// the R-083 suppression scan, the two `ProfileReportBuilder.Build` calls and
// the report write. Lives in its own type so ProfileCheck stays the
// orchestrator under the SYA0103 coupling ceiling (case 0003 R-050): the
// finalisation here pulls in the verdict pass / suppression-scan / lookup
// machinery without inflating the orchestrator's coupling count. The
// orchestrator still decides the load failure / short-circuit, the build
// invocation, and the verdict-pass entry policy (AnyLintOwnedVerdict +
// FailingContainsCs), and forwards the (report, evidence, inject) tuple
// here for finalisation.
internal static class ProfileReportFinalizer
{
    // Finalise one profile run. The orchestrator owns the temp-root lifetime
    // and the build invocation; this method consumes their output and
    // produces the report the workspace receives. The two `ProfileReport`
    // writes reproduce the no-verdict / verdict-pass pair ProfileCheck used to
    // inline: the verdict-pass decision uses the same Failing list R-011
    // produced (case 0006 step 7 T2 review) and the verdict-pass result folds
    // into the report only when the pass actually ran.
    //
    // 0006 step 4 plan item 16 (report severities): `profileSeverities` is
    // the profile's id -> lower-case severity map (ProfileGuard.Severities
    // on the guard-checked text) the lookup reads for its profile-level
    // layer; null when gate.json names no profile - the lookup uses the
    // main / test-project / bulk / build-level order as before.
    public static async Task<int> FinalizeAsync(
        string workspaceFullPath,
        WorkspaceSettings settings,
        WorkingTreeChange change,
        CheckReport report,
        Sy11a.Gate.BuildEvidence? evidence,
        InjectPolicy? inject,
        IReadOnlyList<VerdictEntry> verdictEntries,
        string toolVersion,
        IReadOnlyDictionary<string, string>? profileSeverities,
        CancellationToken ct)
    {
        string createdUtc = CreatedUtc();

        // 0006 step 2 round 11 (ruling 2026-10-17): the policy-severity lookup
        // is built from the same InjectPolicy the trust inputs used, and from
        // the build evidence whose per-project test status decides the
        // TestProjects layer. Both must be non-null; an inject without
        // evidence is a SY-BUILDLOG already-raised run and the lookup would
        // reject the verified originals (the per-project map is empty), so
        // skipping it keeps the report at the build level as before.
        // 0006 step 4 plan item 16: profileSeverities is the profile layer
        // (level 150), null when no profile.
        PolicySeverityLookup? lookup = BuildLookup(inject, evidence, profileSeverities);

        // 0006 R-044 / step 4 plan item 19 (S4): the per-file habit
        // judge runs once here, before any report builder call. The
        // result feeds both the no-verdict and the verdict-pass build
        // paths so the two reports agree. The finalizer is the `check`
        // half of the profile run (the census does not reach here, per
        // the plan's slice split), so this is the only call site that
        // hands habits to `ProfileReportBuilder.Build`. The step is
        // skipped when there are no changed `.cs` files (JudgeAsync
        // produces an empty `ProfileHabits`); its git errors propagate
        // the same way the change computation's failures do.
        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(settings.Repository, change, ct).ConfigureAwait(false);

        ProfileReport noVerdictReport = ProfileReportBuilder.Build(report, change, settings.Repository, toolVersion, createdUtc, verdicts: null, policySeverity: lookup, habits: habits);

        bool needsVerdictPass = AnyLintOwnedVerdict(verdictEntries) || FailingContainsCs(noVerdictReport.Failing);
        bool needsSuppressionScan = HasChangedCsFile(change);
        if (!needsVerdictPass && !needsSuppressionScan)
        {
            return WriteReport(workspaceFullPath, noVerdictReport);
        }

        List<ProfileProblem> verdictProblems = [];
        ProfileVerdictPass? verdictPass = await BuildVerdictPassAsync(
            verdictEntries, evidence, settings.Repository, verdictProblems, ct).ConfigureAwait(false);

        if (verdictProblems.Count > 0)
        {
            report = report with
            {
                Problems = [.. report.Problems, .. verdictProblems.Select(static p => new ToolProblem(p.Id, p.Message))],
            };
        }

        // Case 0006 step 7 R-083 helper. The helper lives here (not inline in
        // `FinalizeAsync`) so the body of `FinalizeAsync`
        // stays under the MA0051 60-line limit; the helper returns the
        // updated `CheckReport` (a record, so the with-expression is
        // the only way to evolve it).
        if (needsSuppressionScan)
        {
            report = ApplyR083SuppressionScan(report, verdictPass, change);
        }

        ProfileReport profileReport = ProfileReportBuilder.Build(report, change, settings.Repository, toolVersion, createdUtc, verdictPass, lookup, habits: habits);
        return WriteReport(workspaceFullPath, profileReport);
    }

    // 0006 step 2 round 11 (ruling 2026-10-17, "findings never stop the
    // build"): the lookup wraps the verified-original globalconfigs (the
    // InjectPolicy.Snapshot's recorded hashes) and the per-project test
    // status BuildEvidence carries. Both inputs must be present for a usable
    // lookup - an inject without evidence means SY-BUILDLOG already fired
    // and the build evidence is null, so passing the lookup through with
    // null evidence would have Build return null anyway. Skipping the Build
    // here saves the rejected-originals branch from running twice.
    // 0006 step 4 plan item 16: profileSeverities is the profile layer;
    // null when no profile.
    private static PolicySeverityLookup? BuildLookup(
        InjectPolicy? inject,
        Sy11a.Gate.BuildEvidence? evidence,
        IReadOnlyDictionary<string, string>? profileSeverities)
    {
        if (inject is null || evidence is null)
        {
            return null;
        }

        return PolicySeverityLookup.Build(inject, evidence, profileSeverities);
    }

    // Case 0006 step 7 R-083: every changed `.cs` file is scanned
    // for new `#pragma warning disable <id>` directives and
    // `[SuppressMessage]` / `[UnconditionalSuppressMessage]`
    // attributes on a changed line; the sites the plain policy
    // gates (or the sites with a null RuleId, fail closed) become
    // SY-SUPPRESS findings added to the report's `Findings`
    // before ProfileReportBuilder runs, so R-011 classifies them
    // as failing like any other finding on a changed line. The
    // scan reuses the verdict pass's `VerdictCompilations`
    // instance so the per-project compilations are built at most
    // once per run; the suppression scan has no second
    // BuildEvidence parse or Csc command-line parse. The plain
    // policy is the embedded `RuleCatalog`; step 4's overlay is
    // not in place (case 0006 step 7 decision 6).
    //
    // Review 4 (case 0006 step 7 T3 point 2 review 4): a profile
    // run with a changed `.cs` file but no `verdictPass` (the
    // verdict pass returned null because `BuildEvidence` is null;
    // `BuildVerdictPassAsync` only ever returns null in that
    // case) must not silently skip the R-083 scan - the SY-BUILDLOG
    // the build pipeline raised when it rejected the record
    // already routes the run to exit 2, but the defensive check
    // here covers any future code path where the verdict pass is
    // null without one of those problems being present: a missing
    // SY-EVIDENCE means the operator would never know the R-083
    // scan could not run, so add one before the problems-win rule
    // leaves the report.
    private static CheckReport ApplyR083SuppressionScan(
        CheckReport report,
        ProfileVerdictPass? verdictPass,
        WorkingTreeChange change)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(change);

        if (verdictPass is null)
        {
            if (!HasEvidenceProblem(report.Problems))
            {
                return report with
                {
                    Problems = [.. report.Problems,
                        new ToolProblem(EvidenceCrossCheck.EvidenceProblemId,
                            "no per-project compilations available; the R-083 suppression scan could not run"),
                    ],
                };
            }

            return report;
        }

        IReadOnlyList<Finding> suppressionFindings = ProfileSuppressionScan.Run(
            verdictPass.Compilations, change, EmbeddedRuleCatalog.Value);
        if (suppressionFindings.Count is 0)
        {
            return report;
        }

        return report with
        {
            Findings = [.. report.Findings, .. suppressionFindings],
        };
    }

    private static bool AnyLintOwnedVerdict(IReadOnlyList<VerdictEntry> verdictEntries)
    {
        foreach (VerdictEntry entry in verdictEntries)
        {
            if (!ProfileRuleOwnership.IsArchOwned(entry.Rule))
            {
                return true;
            }
        }

        return false;
    }

    private static bool FailingContainsCs(IReadOnlyList<ProfileFinding> failing)
    {
        foreach (ProfileFinding finding in failing)
        {
            if (finding.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // The R-083 suppression scan needs compilations when at least one
    // `.cs` file is in the change, so the scan can be skipped
    // entirely (no compilations built, no extra findings emitted)
    // when the change is purely non-`.cs` (an `.editorconfig`, a
    // `.csproj`, etc.). R-011 already classifies a SY-SEVERITY /
    // SY-NOWARN finding on a changed line as failing; the suppression
    // scan only adds directive/attribute sites the SARIF pass
    // misses.
    private static bool HasChangedCsFile(WorkingTreeChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        foreach (string path in change.Lines.Files.Keys)
        {
            if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // True when the report already carries a SY-BUILDLOG (the build
    // pipeline rejected the evidence record, the only path that makes
    // `BuildVerdictPassAsync` return null today) or a SY-EVIDENCE
    // problem. The R-083-suppression-scan-could-not-run guard only
    // adds a SY-EVIDENCE problem when one of these is missing, so
    // the existing problems-win rule continues to drive the run to
    // exit 2 in the rejection case and the guard never duplicates
    // an existing message.
    private static bool HasEvidenceProblem(IReadOnlyList<ToolProblem> problems)
    {
        foreach (ToolProblem problem in problems)
        {
            if (problem.Id is BuildEvidenceReader.ProblemId or EvidenceCrossCheck.EvidenceProblemId)
            {
                return true;
            }
        }

        return false;
    }

    // Build the per-project compilations and the verdict-check results. A
    // project context whose Csc task recorded no command line adds a
    // SY-EVIDENCE problem so the gate fails closed the same way the
    // SARIF/logger cross-check does (the existing problems-win rule routes
    // the run to exit 2); the problems are collected here and folded into
    // the CheckReport above. With no BuildEvidence (the build produced no
    // logger record and SY-BUILDLOG already raised), the pass is null and
    // SY-EVIDENCE cannot be raised; the run writes the no-verdict report
    // it already built. The verdict-check results come from
    // `VerdictCompilations.CheckAll(entries, owns)` (the gate's Roslyn-
    // free surface added in case 0006 step 7 T3 part 1) rather than from
    // `VerdictCheck.CheckAll` directly; the verdict pass no longer
    // threads Compilation types through the lint profile layer.
    private static async Task<ProfileVerdictPass?> BuildVerdictPassAsync(
        IReadOnlyList<VerdictEntry> verdictEntries,
        Sy11a.Gate.BuildEvidence? evidence,
        string repositoryRoot,
        List<ProfileProblem> verdictProblems,
        CancellationToken ct)
    {
        if (evidence is null)
        {
            return null;
        }

        VerdictCompilations compilations = await ProfileCompilations.BuildAsync(evidence, repositoryRoot, verdictProblems, ct).ConfigureAwait(false);

        IReadOnlyList<VerdictCheckResult> results = compilations.CheckAll(
            verdictEntries,
            owns: static id => !ProfileRuleOwnership.IsArchOwned(id));

        return new ProfileVerdictPass(compilations, results);
    }

    // The contract of R-005: the Markdown goes to stdout, the report path
    // after it, and the exit code is the report's - the error path's
    // writer (WorkspaceErrorReport.WriteReport, the lint's descriptor), so
    // a report that carries a sandbox refusal of the workspace is withheld
    // from it here too (#1447).
    private static int WriteReport(string workspaceFullPath, ProfileReport report) =>
        ProfileErrorReport.Check.WriteReport(workspaceFullPath, report);

    private static string CreatedUtc() => DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
}