using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Verdicts;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// The profile report (R-004 / R-005 / R-011) for `sy11a-arch check
// --changed --workspace`. Every use-walk finding is classified against
// the change: failing when its location intersects a changed line, nearby
// when it sits in a changed file on unchanged lines, and otherwise
// unchanged-file (0 here: the walk only touches changed files). There are
// no bypasses in arch (`bypasses: []`). Loader failures do not reach the
// builder - they become an error report earlier (`ArchProfileCheck`
// converts the `LoadCommandResult.Failed` to a ProfileProblem and exits
// 2 before the walk runs) - so the only problems the builder sees are
// the ones the walk produced (SY-NOTBUILT for CS errors in changed files,
// SY-LOAD from the once-per-run rule pass context build, which gates both
// the R-054 project reference pass and the SYA1003 cycle pass, or from a
// project evaluation failure inside the R-054 pass). Any
// problem means status "error" and exit 2. The order is deterministic:
// path, start line, start column, rule id.
//
// The metric findings (SYA0101 / SYA0102 / SYA0103 / SYA0104 / SYA0107)
// are symbol-wide (R-012): the walk pre-classifies them into
// `SymbolWideFailing` (gating, SYA0101 / SYA0107) and `SymbolWideNearby`
// (report-only, SYA0102 / SYA0103 / SYA0104) on the symbol, not on the
// line. The SYA1003 cycle findings (R-052) join `SymbolWideFailing` the
// same way: a cycle is judged whole, so it gates whatever lines the
// change touches. They join the failing / nearby lists without the line
// test. In profile mode SYA0101 / SYA0107 carry warn effect
// (rule-kinds.json, 2026-10-18), so the warning split below moves them
// to `warnings` and the run keeps going.
//
// With the optional `verdictPass` parameter the report is the
// post-verdict view (case 0006 R-080 to R-082): every failing `.cs`
// finding whose containing member is covered by a still-valid verdict
// moves to the accepted list (with the verdict's reason and approval
// date); verdicts that no longer apply are listed under
// `expiredVerdicts` in file order. `null` keeps the report byte-
// identical to today's shape (no `accepted`, no `expiredVerdicts`, no
// `symbol`/`bodyHash` on the still-failing findings).
internal static class ArchProfileReportBuilder
{
    // The optional `kinds` parameter is appended LAST so existing callers
    // that pass `verdictPass` positionally at the sixth slot keep
    // compiling unchanged. null falls back to `RuleKinds.Embedded`,
    // the policy shipped inside the gate assembly (0006 step 4).
    public static ProfileReport Build(
        ArchProfileWalkResult walked,
        WorkingTreeChange change,
        string toolVersion,
        string createdUtc,
        string toolName,
        ArchProfileVerdictPass? verdictPass = null,
        RuleKinds? kinds = null)
    {
        List<ProfileFinding> failing = [];
        List<ProfileFinding> nearby = [];
        CollectClassifiedFindings(walked, change, failing, nearby);

        // 0006 step 4: warn-effect findings on the change go to
        // `warnings` and never fail the run; an unknown rule id
        // stays in `failing` (it blocks). The split runs BEFORE
        // the verdict pass, so the pass works against the
        // block-effect remainder only, and status / exit code stay
        // decided by `failing.Count` below.
        RuleKinds effectiveKinds = kinds ?? RuleKinds.Embedded;
        IReadOnlyList<ProfileFinding> taken = ProfileEffects.TakeWarnings(failing, static f => f.RuleId, effectiveKinds);
        List<ProfileFinding> warnings = [.. taken.Select(f => ProfileEffects.MarkWarning(f, effectiveKinds))];

        // Verdict pass (case 0006 R-080 to R-082). With `verdictPass`,
        // every failing `.cs` finding is resolved to its member key;
        // a still-valid verdict moves the finding to the accepted
        // list. Verdicts that no longer apply go into the expired
        // list. Status and exit code are computed AFTER this pass
        // (`StatusAndExitCode` below, run against the post-pass
        // `failing` count), so an accepted finding does not fail.
        List<ProfileAcceptedFinding>? accepted = null;
        List<ProfileExpiredVerdict>? expired = null;
        if (verdictPass is not null)
        {
            ApplyVerdicts(failing, verdictPass, effectiveKinds, out accepted, out expired);
        }

        // An id with no kind fails closed: tag it "unknown"/"block" so the
        // report says the id had no kind. Known block findings stay untouched.
        failing = failing.ConvertAll(f => ProfileEffects.MarkUnknown(f, effectiveKinds));

        (string status, int exitCode) = StatusAndExitCode(walked.Problems.Count, failing.Count);

        return new ProfileReport(
            1,
            status,
            exitCode,
            change.BaseRef,
            change.BaseSha,
            change.Lines.Files.Count,
            toolVersion,
            createdUtc,
            OrderFindings(failing),
            OrderFindings(nearby),
            [],
            walked.Problems,
            UnchangedFileFindings: 0,
            Tool: toolName,
            Accepted: accepted,
            ExpiredVerdicts: expired,
            Warnings: warnings.Count > 0 ? OrderFindings(warnings) : null);
    }

    // The block-effect findings of the walk on the change: what is left in
    // `failing` after the effect split (#512 item 5). The verdict pass is
    // decided from this list, not from the walk before the split, so a run
    // whose failing findings are all warnings builds no verdict pass for them.
    public static IReadOnlyList<ProfileFinding> BlockingFindings(
        ArchProfileWalkResult walked,
        WorkingTreeChange change,
        RuleKinds? kinds = null)
    {
        List<ProfileFinding> failing = [];
        CollectClassifiedFindings(walked, change, failing, []);
        _ = ProfileEffects.TakeWarnings(failing, static f => f.RuleId, kinds ?? RuleKinds.Embedded);
        return failing;
    }

    // Classification (R-011) of the walk's findings against the change.
    // Line-based findings go through `ClassifyInto`, then the symbol-wide
    // ones (R-012) join failing / nearby without the line test.
    private static void CollectClassifiedFindings(
        ArchProfileWalkResult walked,
        WorkingTreeChange change,
        List<ProfileFinding> failing,
        List<ProfileFinding> nearby)
    {
        foreach (ProfileFinding finding in walked.Findings)
        {
            ClassifyInto(finding, change, failing, nearby);
        }

        failing.AddRange(walked.SymbolWideFailing);
        nearby.AddRange(walked.SymbolWideNearby);
    }

    // Status / exit: problems win (R-005). The walk's problems
    // (SY-NOTBUILT, SY-LOAD) are the only ones the builder sees.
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

    // Classification (R-011): failing when the change touches the
    // finding's location; nearby when the change touches the file at
    // all (the walk only visits changed files, so this is the only other
    // case). The `unchangedFileFindings` counter counts line-based
    // findings only; symbol-wide findings (metrics, R-012) and
    // cross-project cycle findings (SYA1003, R-052) are not counted
    // there and gate whatever lines the change touches.
    private static void ClassifyInto(
        ProfileFinding finding,
        WorkingTreeChange change,
        List<ProfileFinding> failing,
        List<ProfileFinding> nearby)
    {
        if (change.Lines.Touches(finding.Path, finding.StartLine, finding.EndLine))
        {
            failing.Add(finding);
            return;
        }

        nearby.Add(finding);
    }

    // Deterministic order: path, start line, start column, rule id. The
    // writer renders findings in list order, and a stable order means
    // two runs against the same change produce the same report.
    private static List<ProfileFinding> OrderFindings(List<ProfileFinding> findings)
    {
        return [.. findings
            .OrderBy(static f => f.Path, StringComparer.Ordinal)
            .ThenBy(static f => f.StartLine)
            .ThenBy(static f => f.StartColumn)
            .ThenBy(static f => f.RuleId, StringComparer.Ordinal),];
    }

    // Verdict pass (case 0006 R-080 to R-082, plan Decision 2): the
    // matcher lives in `Sy11a.Gate.Verdicts.VerdictApplication` so
    // arch and lint do not own two copies of the same loop. Each
    // failing `ProfileFinding` is resolved to its containing
    // member's symbol key through `VerdictCompilations.KeyAt` (a
    // `.cs` file only, otherwise null); a still-valid verdict moves
    // the finding to the accepted list with the verdict's reason and
    // approval date; an unmatched key keeps the finding failing with
    // `Symbol` and `BodyHash` set so the operator can copy them into
    // `verdicts.proposed.yaml` (R-082). Verdicts whose state is
    // `Gone` or `Changed` go into `expiredVerdicts` in `results`
    // order, with the same `gone`/`changed` strings and `yyyy-MM-dd`
    // date format lint uses (so the two tools' reports stay byte-
    // identical for the same case).
    //
    // The pass walks the failing list as a source; it writes back
    // the surviving entries. Status and exit code are computed AFTER
    // this pass (`StatusAndExitCode` below), so an accepted finding
    // does not fail (correct behaviour, distinct from the
    // `verdict pass is purely a filter` reading the inline pass used
    // to carry). Symbol-wide failing findings (`SymbolWideFailing`)
    // are folded in by the caller before this is reached and are
    // filtered the same way: their path may end in `.cs` (the metric
    // pass records the source path), so they pick up
    // `Symbol`/`BodyHash` or move to accepted the same way line-
    // based findings do.
    private static void ApplyVerdicts(
        List<ProfileFinding> failing,
        ArchProfileVerdictPass verdictPass,
        RuleKinds kinds,
        out List<ProfileAcceptedFinding>? accepted,
        out List<ProfileExpiredVerdict>? expired)
    {
        // SYA1003 takes no verdict (review, 0006 R-052): a
        // cycle is recorded only through `debt` rules, so a verdict on
        // the member holding the cycle's representative use must not
        // accept the cycle. A null key keeps the finding in
        // `StillFailing` (VerdictApplication.Apply).
        VerdictApplicationResult<ProfileFinding> applied = VerdictApplication.Apply(
            failing,
            finding => finding.RuleId is not "SYA1003"
                && finding.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    ? verdictPass.Compilations.KeyAt(finding.Path, finding.StartLine, finding.StartColumn, [])
                    : null,
            static finding => finding.RuleId,
            verdictPass.Results,
            ruleId => ProfileEffects.IsWarning(ruleId, kinds));

        failing.Clear();
        foreach (FailingItem<ProfileFinding> still in applied.StillFailing)
        {
            failing.Add(still.Key is null
                ? still.Item
                : still.Item with { Symbol = still.Key.Symbol, BodyHash = still.Key.BodyHash });
        }

        accepted = null;
        foreach (AcceptedItem<ProfileFinding> item in applied.Accepted)
        {
            AddOrCreate(ref accepted, new ProfileAcceptedFinding(
                item.Item,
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

    // Lazily create the list the verdict pass actually fills, so an
    // empty result keeps the field null and the JSON byte-identical to
    // the schema-1 baseline. `item` is appended verbatim.
    private static void AddOrCreate<T>(ref List<T>? list, T item)
    {
        list ??= [];
        list.Add(item);
    }
}
