
namespace Sy11a.Test.Cli;

// What the base run of one test class yielded: either its per-data-row TRX results (Ran) or the reason there are
// none (NotRun: the build failed with these codes, the project is large tier, the time guard fired). The results
// are the whole class's, so the verdict can see a class that crashed as a whole (broken-class control).
internal sealed record BaseRunEvidence
{
    private BaseRunEvidence(IReadOnlyList<TrxTestResult> classResults, VacuityUnrunKind? unrunKind, string? unrunDetail)
    {
        ClassResults = classResults;
        UnrunKind = unrunKind;
        UnrunDetail = unrunDetail;
    }

    public IReadOnlyList<TrxTestResult> ClassResults { get; }

    public VacuityUnrunKind? UnrunKind { get; }

    public string? UnrunDetail { get; }

    public static BaseRunEvidence Ran(IReadOnlyList<TrxTestResult> classResults) => new(classResults, unrunKind: null, unrunDetail: null);

    public static BaseRunEvidence NotRun(VacuityUnrunKind kind, string detail) => new(classResults: [], unrunKind: kind, unrunDetail: detail);
}
