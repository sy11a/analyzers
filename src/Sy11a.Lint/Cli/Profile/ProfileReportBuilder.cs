using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Verdicts;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// Builds the profile report (R-004/R-005) from the trusted pipeline's
// CheckReport and the working-tree change. Every finding is classified
// against the change (R-011): failing when its file is new in the change or
// its location intersects a changed line, nearby when it sits in a changed
// file on unchanged lines, bypass when it is a configuration-line weakening
// of a gated rule (BypassRules) without being on a changed line itself —
// it is reported, never failing today, profile-level — and otherwise only
// counted. The pipeline's tool problems go in verbatim; any problem means
// status error and exit 2, per the command-line contract: 0 clean, 1
// failing findings, 2 problems.
//
// R-060 second guard: findings whose rule ID is arch-owned
// (ProfileRuleOwnership.IsArchOwned) are dropped before classification so a
// repository's .editorconfig cannot beat the globalconfig and let an arch-
// owned id fall through into failing/nearby/bypass. The verdict-pass split
// in ProfileCheck already uses IsArchOwned, so this filter mirrors the
// existing ownership decision. Only profile-mode callers route through
// here; 0001 callers use ReportBuilder.Build and never see this filter.
//
// Plan-step4 item 16: when the optional policy lookup rewrites
// a finding's level to `none` (a consistency rule the profile turned
// off), the finding is dropped from `warnings` (warn-effect findings
// only) and `nearby`. `failing` keeps it: `ForFinding` can return `none`
// for a blocking one — a shared file in a test and a production project,
// or a policy-`none` rule a repository config raised, which today is
// tagged unknown/block and would silently slip through into a clean
// report if dropped here. `ApplyPolicyDroppingNone` is the single funnel
// for `warnings` and `nearby` and applies the `none` filter on top of
// `ApplyPolicy`; today the build does not emit such a finding, so a
// report without a `none` mapping stays byte-identical to today's
// schema-1 baseline.
//
// When the optional `verdicts` parameter is non-null, the report is the
// post-verdict view (case 0006 R-080 to R-082): the compilations have
// been built from the build logger's Csc command lines and every
// failing finding whose containing member is covered by a still-valid
// verdict is moved to the accepted list (with the verdict's reason and
// approval date). Verdicts that no longer apply are listed in
// expiredVerdicts in file order; the verdict pass never resolves the
// status or the exit code, the final failing list does.
//
// When the optional `habits` parameter is non-null, the per-file habit
// (case 0006 R-044, plan-step4 item 19) is applied: every entry in the
// classified failing-with-source list for which `habits.Drops(...)` is
// true is removed BEFORE the warnings split, and replaced by a habit
// warning only where the counted site deviates from the file's habit -
// a finding at a counted site whose variant FOLLOWS the file's habit
// is dropped silently, with no deviation to warn. The habit's own
// warnings (one per head-side site whose variant is not the file's
// variant) are appended to the report's `warnings` list. The IDE1006
// carve-out (track C ruling) drops an IDE1006 finding only when its
// span equals one of the family's DroppableSites; any other IDE1006
// finding is plain consistency and stays in the report. With `habits`
// null, the list is untouched and the report's `warnings` field is null
// whenever the split produces an empty list - byte-identical to today's
// schema-1 baseline.
internal static class ProfileReportBuilder
{
    // Round 11 (ruling 2026-10-17, "findings never stop the build"): the
    // optional PolicySeverityLookup is non-null only in profile mode with
    // an inject, and its OverrideLevel(...) rewrites the finding's `level`
    // from the build's reported value (the demoted `warning`) back to the
    // policy's verified-original severity (`error` etc.) so the profile
    // report shows what the gate would have produced in --full. null in
    // every 0001 code path; every existing signature-compatible caller
    // (no lookup passed) keeps its prior output byte-for-byte.
    //
    // The lookup parameter is appended LAST so existing callers that pass
    // verdicts positionally at the sixth slot keep compiling unchanged
    // (the verdict-pass positional is the contract the verdict-pass tests
    // rely on; the lookup is the new round-11 addition and only ProfileCheck
    // passes it positionally).
    //
    // 0006 R-044 / step 4 plan item 19 (S4): `habits` is the per-file
    // habit the JudgeAsync step produced for this profile run. The
    // finalizer passes it explicitly; the census (which does not run
    // the judge) never reaches here, so a null `habits` keeps the
    // report byte-identical to today's schema-1 baseline.
    public static ProfileReport Build(
        CheckReport report,
        WorkingTreeChange change,
        string repositoryRoot,
        string toolVersion,
        string createdUtc,
        ProfileVerdictPass? verdicts = null,
        PolicySeverityLookup? policySeverity = null,
        RuleKinds? kinds = null,
        ProfileHabits? habits = null)
    {
        ClassificationResult classified = ClassifyFindings(report.Findings, change, repositoryRoot);

        // Per #293 slice 1b: a build that did not complete makes the
        // analysis incomplete; the collected toolchain errors join the
        // existing ToolProblems so a non-empty problems list routes to
        // status error / exit 2 (the messages-win rule).
        IReadOnlyList<ProfileProblem> incompleteProblems = IncompleteBuildProblems(report.Findings, repositoryRoot);

        // 0006 step 4: warn-effect findings on the change go to
        // `warnings` and never fail the run; an unknown rule id
        // stays in `failing` (it blocks).
        RuleKinds effectiveKinds = kinds ?? RuleKinds.Embedded;

        ApplyHabitsFilter(classified.FailingWithSource, habits);

        List<ProfileFinding> warnings = SplitAndMarkWarnings(classified.FailingWithSource, policySeverity, effectiveKinds);
        List<ProfileFinding>? reportWarnings = BuildReportWarnings(warnings, habits);

        List<ProfileAcceptedFinding>? accepted = null;
        List<ProfileExpiredVerdict>? expired = null;
        if (verdicts is not null)
        {
            ApplyVerdicts(classified.FailingWithSource, verdicts, policySeverity, effectiveKinds, out accepted, out expired);
        }

        List<ProfileFinding> failing = BuildFailingList(classified.FailingWithSource, policySeverity, effectiveKinds);
        List<ProfileFinding> nearby = ApplyPolicyDroppingNone(policySeverity, classified.Nearby);

        (string status, int exitCode) = StatusAndExitCode(
            report.Problems.Count + incompleteProblems.Count, failing.Count);

        // The profile report shape (schema 1): the verdict-pass fields
        // are null whenever no verdict pass ran; the warnings field is
        // null whenever both halves (the split warnings and the habit
        // warnings) are empty, so a verdict- and habit-free run
        // serialises byte-identical to today's schema-1 baseline.
        return new ProfileReport(
            1,
            status,
            exitCode,
            change.BaseRef,
            change.BaseSha,
            change.Lines.Files.Count,
            toolVersion,
            createdUtc,
            failing,
            nearby,
            classified.Bypasses,
            [.. report.Problems.Select(static p => new ProfileProblem(p.Id, p.Message)), .. incompleteProblems],
            classified.UnchangedFileFindings,
            Tool: null,
            Accepted: accepted,
            ExpiredVerdicts: expired,
            Warnings: reportWarnings,
            Sandbox: report.Run?.Sandbox,
            Notes: SandboxNotes(report.Findings));
    }

    // 0006 R-044 / step 4 plan item 19 (S4): apply the per-file habit to the
    // classified failing-with-source list BEFORE the warnings split, so the
    // drop covers both halves of the split (a finding the analyzer calls
    // warn and one it calls block are both dropped, and replaced by a habit
    // warning only where the counted site deviates from the file's habit -
    // a finding at a counted site that follows the habit is dropped
    // silently, no deviation to warn). The IDE1006 carve-out (track C
    // ruling) is applied inside `habits.Drops`: a finding of the
    // field-prefix family is dropped only when its span equals one of the
    // family's DroppableSites exactly; any other IDE1006 finding is plain
    // consistency and stays in the report. Drops consumes the
    // repo-relative, '/'-separated `Path` the classification step has
    // already produced, so the same shape `ProfileHabits` expects
    // (ChangedLines keys) is what reaches it. With `habits` null the list
    // is untouched.
    private static void ApplyHabitsFilter(
        List<(Finding Source, ProfileFinding Finding)> failingWithSource,
        ProfileHabits? habits)
    {
        if (habits is null)
        {
            return;
        }

        _ = failingWithSource.RemoveAll(entry =>
            habits.Drops(
                entry.Finding.RuleId,
                entry.Finding.Path,
                entry.Finding.StartLine,
                entry.Finding.StartColumn,
                entry.Finding.EndLine,
                entry.Finding.EndColumn));
    }

    // 0006 R-044 / step 4 plan item 19 (S4): the habit's own warnings (the
    // deviation warnings ProfileHabitStep.JudgeAsync produced, one per
    // head-side site whose variant is not the file's variant) join the
    // report's `warnings` list. The two halves merge into ONE list sorted by
    // the total order of ProfileHabitStep.WarningComparer (path, start,
    // end, rule id, message), so the JSON the report serialises is the
    // same across runs. The combined list stays null only
    // when both halves are empty, so a report without warnings - habit or
    // otherwise - serialises byte-identical to today's schema-1 baseline.
    private static List<ProfileFinding>? BuildReportWarnings(
        List<ProfileFinding> warnings,
        ProfileHabits? habits)
    {
        if (warnings.Count is 0 && habits?.Warnings.Count is null or 0)
        {
            return null;
        }

        List<ProfileFinding> reportWarnings = [with(warnings.Count + (habits?.Warnings.Count ?? 0)), .. warnings];
        if (habits is not null)
        {
            reportWarnings.AddRange(habits.Warnings);
        }

        reportWarnings.Sort(ProfileHabitStep.WarningComparer.Instance);
        return reportWarnings;
    }

    // 0006 step 4 helper (lint-side): map the failing-with-source list
    // through ApplyPolicy (Level stays the policy's verified original
    // severity) and stamp unknown ids as "unknown"/"block" so the report
    // says the id had no kind. Known block findings stay untouched.
    private static List<ProfileFinding> BuildFailingList(
        List<(Finding Source, ProfileFinding Finding)> failingWithSource,
        PolicySeverityLookup? policySeverity,
        RuleKinds kinds)
    {
        return failingWithSource
            .ConvertAll(x => ApplyPolicy(policySeverity, x.Source, x.Finding))
            .ConvertAll(f => ProfileEffects.MarkUnknown(f, kinds));
    }

    // 0006 step 4 helper (lint-side): pull the warn-effect findings out
    // of `failingWithSource` (compacting it in place to the block-effect
    // remainder), map each through `ApplyPolicyDroppingNone` so `Level`
    // stays the policy's verified original severity, drop the `none`
    // findings the lookup silenced, and stamp `Kind` / `Effect` via
    // `MarkWarning`. Lives in lint (not gate) because the same split for
    // arch has no policy-lookup step (the walker does not carry
    // `source.Projects`).
    private static List<ProfileFinding> SplitAndMarkWarnings(
        List<(Finding Source, ProfileFinding Finding)> failingWithSource,
        PolicySeverityLookup? policySeverity,
        RuleKinds kinds)
    {
        IReadOnlyList<(Finding Source, ProfileFinding Finding)> warningsWithSource = ProfileEffects.TakeWarnings(
            failingWithSource, static x => x.Finding.RuleId, kinds);
        List<ProfileFinding> warnings = [];
        foreach (ProfileFinding mapped in ApplyPolicyDroppingNone(policySeverity, warningsWithSource))
        {
            warnings.Add(ProfileEffects.MarkWarning(mapped, kinds));
        }

        return warnings;
    }

    // Round 11 (ruling 2026-10-17, item 5): every list of the profile report
    // that carries a finding level is rewritten to the POLICY's severity for
    // that rule. The helper is the single mapping point: failing, nearby, and
    // accepted findings all flow through it. IncompleteBuildProblems keeps the
    // BUILD level (the toolchain emitted those at error; the policy never sets
    // them); bypasses and expired verdicts carry no finding level. null
    // policySeverity (every 0001 caller, or a profile run whose lookup Build
    // rejected for a missing / changed verified original) keeps the original
    // finding level so the report is byte-identical to today's schema-1
    // baseline.
    private static ProfileFinding ApplyPolicy(
        PolicySeverityLookup? policySeverity,
        Finding source,
        ProfileFinding finding)
    {
        if (policySeverity is null)
        {
            return finding;
        }

        string level = policySeverity.ForFinding(finding.RuleId, source.Projects, finding.Level);
        return finding with { Level = level };
    }

    // Plan-step4 item 16: a consistency rule the profile turns off is not
    // reported as a warn-effect finding. When the lookup maps
    // a finding to `none`, the wrapper skips it; `SplitAndMarkWarnings`
    // drops it from `warnings` and the `nearby` list drops it from
    // nearby. `failing` does NOT drop it (a blocking one can map to
    // `none` — a shared file in a test and a production project, or a
    // policy-`none` rule a repository config raised, which today is
    // tagged unknown/block and would otherwise slip through into a clean
    // report). Today the build does not emit such a finding (the lookup
    // rewrites the level to `none` only for ids the profile or policy
    // explicitly silenced), so the wrapper is the explicit form of an
    // off-by-default filter. Without the lookup, or when no finding
    // maps to `none`, every item passes through and the report stays
    // byte-identical to today's schema-1 baseline.
    private static List<ProfileFinding> ApplyPolicyDroppingNone(
        PolicySeverityLookup? policySeverity,
        IReadOnlyList<(Finding Source, ProfileFinding Finding)> source)
    {
        List<ProfileFinding> result = [];
        foreach ((Finding Source, ProfileFinding Finding) item in source)
        {
            ProfileFinding mapped = ApplyPolicy(policySeverity, item.Source, item.Finding);
            if (!string.Equals(mapped.Level, "none", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(mapped);
            }
        }

        return result;
    }

    // The new finding-classification entry point (R-060 second guard +
    // existing bypass / nearby / failing split). The Lint-side filter for
    // arch-owned ids: a repository's .editorconfig can beat the profile
    // globalconfig (sy11a.inject.globalconfig, global_level = 300); those
    // findings are dropped here so the change classification never sees
    // them. Arch owns these ids in profile mode (R-060), and the verdict
    // split in ProfileCheck.BuildVerdictPassAsync already uses the same
    // ownership test for that side of the report.
    private static ClassificationResult ClassifyFindings(
        IReadOnlyList<Finding> findings,
        WorkingTreeChange change,
        string repositoryRoot)
    {
        List<(Finding Source, ProfileFinding Finding)> nearby = [];
        List<ProfileBypass> bypasses = [];
        List<(Finding Source, ProfileFinding Finding)> failingWithSource = [];
        int unchangedFileFindings = 0;
        foreach (Finding finding in findings)
        {
            // Decision 0009: the sandbox note is not a code finding (empty path).
            // It never lands in failing, nearby, bypasses or the unchanged
            // count; the report states it in `notes` (see SandboxNotes).
            if (IsSandboxNote(finding))
            {
                continue;
            }

            if (ProfileRuleOwnership.IsArchOwned(finding.RuleId))
            {
                continue;
            }

            ClassifyInto(finding, change, repositoryRoot, failingWithSource, nearby, bypasses, ref unchangedFileFindings);
        }

        return new ClassificationResult(nearby, bypasses, failingWithSource, unchangedFileFindings);
    }

    // The built-in SY-SANDBOX note and nothing else (maintainer rule
    // 2026-10-18: no setting may turn another finding into a note).
    private static bool IsSandboxNote(Finding finding)
    {
        return string.Equals(finding.RuleId, ReportBuilder.SandboxNoteRuleId, StringComparison.Ordinal)
            && string.Equals(finding.Level, "note", StringComparison.Ordinal)
            && string.IsNullOrEmpty(finding.Path);
    }

    // #469: the notes of the profile report. Today only the sandbox note on
    // an unsandboxed platform; null when there is none, so the JSON stays
    // byte-identical to the schema-1 baseline.
    private static List<ProfileProblem>? SandboxNotes(IReadOnlyList<Finding> findings)
    {
        List<ProfileProblem> notes = [.. findings.Where(static f => IsSandboxNote(f)).Select(static f => new ProfileProblem(f.RuleId, f.Message))];
        return notes.Count is 0 ? null : notes;
    }

    private sealed record ClassificationResult(
        List<(Finding Source, ProfileFinding Finding)> Nearby,
        List<ProfileBypass> Bypasses,
        List<(Finding Source, ProfileFinding Finding)> FailingWithSource,
        int UnchangedFileFindings);

    // Status / exit code follow from the final failing list exactly as
    // today: any problem (tool or build-incomplete) wins with status
    // "error" and exit 2, then any failing finding gives status
    // "findings" and exit 1, otherwise status "clean" and exit 0.
    private static (string Status, int ExitCode) StatusAndExitCode(int problemCount, int failingCount)
    {
        if (problemCount > 0)
        {
            return ("error", CheckExitCodes.ToolFailure);
        }

        if (failingCount > 0)
        {
            return ("findings", CheckExitCodes.Findings);
        }

        return ("clean", CheckExitCodes.Clean);
    }

    // Verdict pass (case 0006 R-080 to R-082, plan Decision 2): the
    // match lives in `Sy11a.Gate.Verdicts.VerdictApplication` so lint
    // and arch do not own two copies of the same loop. For every
    // failing `(Finding, ProfileFinding)` pair the per-item `keyOf`
    // resolves the containing member's symbol key against the lint
    // built compilations (a `.cs` file only, otherwise null); a
    // still-valid verdict with the same rule + symbol + body hash
    // moves the pair to the accepted list, an unmatched key keeps the
    // pair failing with `Symbol` and `BodyHash` set on the
    // `ProfileFinding`, a null key keeps the pair as-is. Every
    // verdict whose state is `Gone` or `Changed` goes into
    // `expiredVerdicts` in `results` order, and so does every verdict for a
    // rule that warns in profile mode (#512 item 4: its findings never
    // fail, so the verdict accepts nothing). The verdict pass is
    // purely a filter and an annotation: status, exit code, and the
    // unchanged-file / nearby counts do not change. Accepted findings
    // are mapped through ApplyPolicy before being wrapped, so their
    // `Level` is the policy's verified original severity, not the
    // build-time demoted value.
    private static void ApplyVerdicts(
        List<(Finding Source, ProfileFinding Finding)> failing,
        ProfileVerdictPass verdicts,
        PolicySeverityLookup? policySeverity,
        RuleKinds kinds,
        out List<ProfileAcceptedFinding>? accepted,
        out List<ProfileExpiredVerdict>? expired)
    {
        VerdictApplicationResult<(Finding Source, ProfileFinding Finding)> applied = VerdictApplication.Apply(
            failing,
            entry =>
            {
                ProfileFinding finding = entry.Finding;
                return finding.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    ? verdicts.Compilations.KeyAt(finding.Path, finding.StartLine, finding.StartColumn, entry.Source.Projects)
                    : null;
            },
            entry => entry.Finding.RuleId,
            verdicts.Results,
            ruleId => ProfileEffects.IsWarning(ruleId, kinds));

        failing.Clear();
        foreach (FailingItem<(Finding Source, ProfileFinding Finding)> still in applied.StillFailing)
        {
            failing.Add(still.Key is null
                ? still.Item
                : (still.Item.Source, still.Item.Finding with { Symbol = still.Key.Symbol, BodyHash = still.Key.BodyHash }));
        }

        accepted = null;
        foreach (AcceptedItem<(Finding Source, ProfileFinding Finding)> item in applied.Accepted)
        {
            AddOrCreate(ref accepted, new ProfileAcceptedFinding(
                ApplyPolicy(policySeverity, item.Item.Source, item.Item.Finding),
                item.Verdict.Reason,
                VerdictText.Approved(item.Verdict.Approved)));
        }

        expired = null;
        foreach (VerdictCheckResult expiredResult in applied.Expired)
        {
            AddOrCreate(ref expired, new ProfileExpiredVerdict(
                expiredResult.Entry.Rule,
                expiredResult.Entry.Symbol,
                VerdictText.State(expiredResult.State),
                expiredResult.Entry.Reason,
                VerdictText.Approved(expiredResult.Entry.Approved)));
        }
    }

    // Lazily create the list the verdict pass actually fills, so an empty
    // result keeps the field null and the JSON byte-identical to the
    // schema-1 baseline. `item` is appended verbatim.
    private static void AddOrCreate<T>(ref List<T>? list, T item)
    {
        list ??= [];
        list.Add(item);
    }

    // Per #293 slice 1b: one SY-NOTBUILT problem per project, listing the build
    // diagnostics that touched it. The trigger (BuildDiagnosticPrefixes) covers
    // the compiler (CS*), MSBuild (MSB*), the .NET SDK (NETSDK*), and NuGet
    // (NU1*), whether the diagnostic carries a file, a project-level location,
    // or no location at all. Within a project the (code, file) pairs are
    // deduplicated, sorted by code then file, and joined into one parenthetical
    // string so two CS2001 errors in two files of the same project do not
    // produce two problems. The project key is the CompiledProject name from
    // the Finding (the SARIF-side `Projects` column); when a Finding has no
    // project attribution (a project-level diagnostic with no recorded project
    // context) the file itself stands in for the project so the message still
    // names something stable and the run still fails closed.
    private static IReadOnlyList<ProfileProblem> IncompleteBuildProblems(
        IReadOnlyList<Finding> findings, string repositoryRoot)
    {
        Dictionary<string, List<(string Code, string File)>> perProject = [with(StringComparer.Ordinal)];

        foreach (Finding finding in findings)
        {
            if (!string.Equals(finding.Level, "error", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!IsBuildDiagnostic(finding.RuleId))
            {
                continue;
            }

            string relPath = ToRepositoryRelative(finding.Path, repositoryRoot);
            List<string> projectKeys = BuildDiagnosticProjectKeys(finding.Projects, relPath);
            foreach (string projectKey in projectKeys)
            {
                if (perProject.TryGetValue(projectKey, out List<(string Code, string File)>? bucket))
                {
                    bucket.Add((finding.RuleId, relPath));
                }
                else
                {
                    perProject[projectKey] = [(finding.RuleId, relPath)];
                }
            }
        }

        if (perProject.Count is 0)
        {
            return [];
        }

        List<ProfileProblem> result = [with(perProject.Count)];
        foreach (KeyValuePair<string, List<(string Code, string File)>> entry
                 in perProject.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            IEnumerable<(string Code, string File)> uniqueItems = entry.Value
                .Distinct()
                .OrderBy(static i => i.Code, StringComparer.Ordinal)
                .ThenBy(static i => i.File, StringComparer.Ordinal);

            List<string> formatted = [];
            foreach ((string code, string file) in uniqueItems)
            {
                formatted.Add(string.IsNullOrEmpty(file) ? code : $"{code} {file}");
            }

            result.Add(new ProfileProblem(
                "SY-NOTBUILT",
                $"{entry.Key} has build errors ({string.Join("; ", formatted)}); analysis incomplete"));
        }

        return result;
    }

    private static bool IsBuildDiagnostic(string ruleId)
    {
        if (string.IsNullOrEmpty(ruleId))
        {
            return false;
        }

        // Cheap guard: ReportBuilder already turns tool-failure ids into ToolProblems,
        // so they never reach CheckReport.Findings; the skip keeps them out if that ever changes.
        if (ToolFailureRules.Contains(ruleId))
        {
            return false;
        }

        foreach (string prefix in ProfileDefaults.BuildDiagnosticPrefixes)
        {
            if (ruleId.Length > prefix.Length
                && ruleId.StartsWith(prefix, StringComparison.Ordinal)
                && char.IsDigit(ruleId[prefix.Length]))
            {
                return true;
            }
        }

        return false;
    }

    // The project keys for a build diagnostic. An attributed project's name plus
    // `.csproj` reads as a project file (matching the bug repro's "App.csproj
    // did not compile ..." shape); a finding with no project attribution falls
    // back to the file so the message still names a stable thing. Multiple
    // attributed projects each get their own entry, so a single diagnostic
    // shared across two projects both reports. The empty fallback only fires
    // when both lists are empty, which never happens in practice (csc attaches
    // every diagnostic to a project context) but keeps the bucket key
    // non-empty if the SARIF is malformed.
    private static List<string> BuildDiagnosticProjectKeys(IReadOnlyList<string> projects, string path)
    {
        if (projects.Count > 0)
        {
            List<string> keys = [with(projects.Count)];
            foreach (string project in projects)
            {
                keys.Add(project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                    ? project
                    : project + ".csproj");
            }

            return keys;
        }

        if (!string.IsNullOrEmpty(path))
        {
            return [path];
        }

        return ["(unknown project)"];
    }

    private static void ClassifyInto(
        Finding finding,
        WorkingTreeChange change,
        string repositoryRoot,
        List<(Finding Source, ProfileFinding Finding)> failing,
        List<(Finding Source, ProfileFinding Finding)> nearby,
        List<ProfileBypass> bypasses,
        ref int unchangedFileFindings)
    {
        string path = ToRepositoryRelative(finding.Path, repositoryRoot);
        if (change.Lines.Touches(path, finding.StartLine, finding.EndLine))
        {
            ProfileFinding pf = ToProfileFinding(finding, path);
            failing.Add((finding, pf));
            return;
        }

        if (BypassRules.TryGet(finding.RuleId, out RuleInfo? _))
        {
            ClassifyBypass(finding, path, change, failing, bypasses);
            return;
        }

        if (change.Lines.IsChanged(path))
        {
            nearby.Add((finding, ToProfileFinding(finding, path)));
            return;
        }

        unchangedFileFindings++;
    }

    // Pre-existing bypass findings (a config line in an unchanged file) end up
    // in the bypasses list, not in nearby or the unchanged count, so the
    // operator sees the rule they are silencing. With
    // BypassesCoveringChangesFail set, the covers set decides whether the
    // bypass also fails; today the flag is false, so every bypass just
    // reports.
    private static void ClassifyBypass(
        Finding finding,
        string path,
        WorkingTreeChange change,
        List<(Finding Source, ProfileFinding Finding)> failing,
        List<ProfileBypass> bypasses)
    {
        IReadOnlyList<string> covered = CoveredChangedFiles(path, change);
        if (ProfileDefaults.BypassesCoveringChangesFail && covered.Count > 0)
        {
            ProfileFinding pf = ToProfileFinding(finding, path);
            failing.Add((finding, pf));
            return;
        }

        bypasses.Add(new ProfileBypass(
            finding.RuleId,
            finding.Message,
            path,
            finding.StartLine,
            covered));
    }

    // The changed files the bypass may silence. The directory prefix applies
    // ONLY when the bypass path is a relative path inside the repository
    // (not rooted, does not start with `../`) AND has a directory part AND
    // its file name is `.editorconfig` or starts with `Directory.Build.`
    // (OrdinalIgnoreCase) - those two file kinds apply downwards from their
    // own directory, so scoping by their directory is correct. Every other
    // case covers every changed file and fails closed: an absolute path
    // (a run-level SY-BUILDPROP whose root form differs from the repository
    // root, or a `/home/u/.editorconfig` outside the repo), a `../` path
    // (an out-of-tree path that the prefix check would miss), `*.csproj` /
    // `*.props` / `*.targets` (their <Import> and <Compile Include="../...">
    // reach outside the bypass file's directory), `.globalconfig` (the
    // rules engine scopes it globally), and a root-level file (no
    // directory part). Over-reporting the cover set is allowed; under-
    // reporting is what fails open. The list is repository-relative,
    // '/'-separated (matches the ChangedLines key shape the constructor
    // guarantees), and sorted ordinal.
    private static IReadOnlyList<string> CoveredChangedFiles(string bypassPath, WorkingTreeChange change)
    {
        List<string> covered = [];
        if (IsDirectoryScopedBypass(bypassPath))
        {
            int lastSlash = bypassPath.LastIndexOf('/', StringComparison.Ordinal);
            string dirPrefix = bypassPath[..(lastSlash + 1)];
            foreach (string changed in change.Lines.Files.Keys)
            {
                if (changed.StartsWith(dirPrefix, StringComparison.Ordinal))
                {
                    covered.Add(changed);
                }
            }
        }
        else
        {
            covered.AddRange(change.Lines.Files.Keys);
        }

        covered.Sort(StringComparer.Ordinal);
        return covered;
    }

    // The bypass path's directory scope applies only when the path is
    // relative, in-repository, has no `.` or `..` segment (a `./App` or
    // `App/../x/.editorconfig` reaches outside its apparent directory
    // either into the parent or into the resolved name - the prefix
    // comparison below would either under-report by matching the wrong
    // subtree, or match nothing at all), has a directory part, and is named
    // like an .editorconfig or a Directory.Build.* file; the
    // PathHelper.HasUntrustedSpelling gate also refuses a `\\` spelling on
    // Unix (#841: there a backslash is an ordinary file-name character,
    // never a separator, so a `dir\file` spelling must not be scoped by
    // the `/`-prefix comparison below). Anything else (absolute,
    // out-of-tree via `../` or `./`, a `.` / `..` segment anywhere in the
    // middle, a `\\` spelling on Unix, *.csproj / *.props / *.targets with
    // cross-tree Includes and Imports, *.globalconfig, or root-level)
    // covers every changed file - see CoveredChangedFiles for why.
    private static bool IsDirectoryScopedBypass(string bypassPath)
    {
        if (Path.IsPathFullyQualified(bypassPath)
            || PathHelper.HasUntrustedSpelling(bypassPath))
        {
            return false;
        }

        int lastSlash = bypassPath.LastIndexOf('/', StringComparison.Ordinal);
        if (lastSlash <= 0)
        {
            return false;
        }

        string name = Path.GetFileName(bypassPath);
        return string.Equals(name, ".editorconfig", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Directory.Build.", StringComparison.OrdinalIgnoreCase);
    }

    private static ProfileFinding ToProfileFinding(Finding finding, string path)
    {
        return new ProfileFinding(
            finding.RuleId, finding.Level, finding.Message, path,
            finding.StartLine, finding.StartColumn, finding.EndLine, finding.EndColumn);
    }

    // Finding.Path is already repository-relative and '/'-separated for SARIF
    // locations (PathHelper.MakeRepoRelative in ReportBuilder); the run-level
    // findings (SY-BUILDPROP and friends) can carry an absolute path, so an
    // absolute one is made relative here. '\\' becomes '/' on every OS to
    // match the ChangedLines key shape (the constructor normalises every
    // input key the same way).
    private static string ToRepositoryRelative(string path, string repositoryRoot)
    {
        string normalised = path.Replace('\\', '/');
        if (!Path.IsPathFullyQualified(normalised))
        {
            return normalised;
        }

        string root = PathHelper.NormalizeAbsolute(repositoryRoot).TrimEnd('/');
        return normalised.StartsWith(root + "/", StringComparison.Ordinal)
            ? normalised[(root.Length + 1)..]
            : normalised;
    }
}
