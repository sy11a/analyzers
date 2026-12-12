
namespace Sy11a.Test.Cli;

// The vacuity decision for one candidate row (#1120, R-103). Pure. THE evidence rule: a row "fails on base" only
// when its own UnitTestResult has outcome "Failed" in the base TRX. A row missing from the TRX, a NotExecuted
// row, a failed build and a class that crashed as a whole are Unrun, never Shows; no exit code, log text or
// total of zero is read here.
internal sealed record VacuityVerdict(
    VacuityCandidate Candidate,
    VacuityOutcome Outcome,
    VacuityUnrunKind? UnrunKind,
    string? UnrunDetail,
    int RequiredFailures,
    int FailedRows,
    int TotalRows,
    IReadOnlyList<string> PassingRows)
{
    private const string FailedOutcome = "Failed";
    private const string PassedOutcome = "Passed";

    public static VacuityVerdict Decide(VacuityCandidate candidate, BaseRunEvidence evidence)
    {
        if (evidence.UnrunKind is { } kind)
        {
            return Unrun(candidate, kind, evidence.UnrunDetail ?? kind.ToString());
        }

        List<TrxTestResult> classRows = [.. evidence.ClassResults.Where(r => r.MethodKey is { } k && ClassOf(k) == ClassOf(candidate.Key))];
        if (IsBrokenClass(classRows))
        {
            return Unrun(candidate, VacuityUnrunKind.BrokenClass,
                "every row of its class fails on the base with the same fixture failure, so the class crashed as a whole");
        }

        List<TrxTestResult> rows = [.. classRows.Where(r => r.MethodKey == candidate.Key)];
        if (rows.Count is 0)
        {
            return Unrun(candidate, VacuityUnrunKind.MissingFromTrx, "no result for it in the base TRX");
        }

        int failed = rows.Count(r => r.Outcome == FailedOutcome);
        string[] passing = [.. rows.Where(r => r.Outcome == PassedOutcome).Select(r => r.TestName)];
        int required = Math.Min(RequiredFor(candidate, rows.Count), rows.Count);
        if (failed < required && failed + passing.Length < rows.Count && rows.Count - passing.Length >= required)
        {
            // Unrun only while the outcome could still change: rows that passed already settle a vacuous row.
            string[] notRun = [.. rows.Where(r => r.Outcome is not (FailedOutcome or PassedOutcome)).Select(r => r.TestName)];
            return Unrun(candidate, VacuityUnrunKind.NotExecuted,
                "not executed on the base: " + string.Join(", ", notRun));
        }

        bool shows = failed >= required;
        VacuityOutcome outcome = (shows, candidate.IsPinned) switch
        {
            (true, false) => VacuityOutcome.Shows,
            (true, true) => VacuityOutcome.PinnedMarkerNotNeeded,
            (false, true) => VacuityOutcome.Pinned,
            (false, false) => VacuityOutcome.Vacuous,
        };
        return new VacuityVerdict(candidate, outcome, UnrunKind: null, UnrunDetail: null, required, failed, rows.Count, passing);
    }

    // The theory rules of plan section 1. A plain [Fact] is one row that must fail. A new theory: every data row.
    // An existing InlineData-only theory with k added: at least k. Any other changed theory: at least one.
    private static int RequiredFor(VacuityCandidate candidate, int rowCount)
    {
        if (!candidate.IsTheory)
        {
            return 1;
        }

        if (candidate.IsNew)
        {
            return rowCount;
        }

        if (candidate.OnlyInlineData && candidate.BaseInlineDataCount is { } baseCount)
        {
            return Math.Max(1, candidate.InlineDataCount - baseCount);
        }

        return 1;
    }

    // Broken-class control: two or more rows, all failed, all with the same fixture failure of xUnit ("Class
    // fixture type 'X' threw in its constructor"/"...InitializeAsync", also collection and assembly fixtures).
    // An ordinary assertion message is never a crash, and the same assertion message on every row is a row's
    // own Failed result (R-103).
    private static bool IsBrokenClass(List<TrxTestResult> classRows)
    {
        if (classRows.Count < 2 || classRows.Exists(r => r.Outcome != FailedOutcome))
        {
            return false;
        }

        string? first = FirstLine(classRows[0].Message);
        return IsFixtureFailure(first) && classRows.TrueForAll(r => FirstLine(r.Message) == first);
    }

    private static bool IsFixtureFailure(string? line)
    {
        return !string.IsNullOrEmpty(line)
            && line.Contains("fixture type", StringComparison.Ordinal)
            && line.Contains(" threw in ", StringComparison.Ordinal);
    }

    private static string? FirstLine(string? message)
    {
        if (message is null)
        {
            return null;
        }

        int end = message.IndexOfAny(['\r', '\n']);
        return (end < 0 ? message : message[..end]).Trim();
    }

    private static string ClassOf(string key)
    {
        int dot = key.LastIndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? key : key[..dot];
    }

    private static VacuityVerdict Unrun(VacuityCandidate candidate, VacuityUnrunKind kind, string detail) =>
        new(candidate, VacuityOutcome.Unrun, kind, detail, 0, 0, 0, []);
}
