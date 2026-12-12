namespace Sy11a.Gate.MsbuildEvidence;

public sealed record ReplayerOutcome(bool IsSuccess, string? EvidenceRecordPath, ToolProblem? Problem)
{
    public static ReplayerOutcome Success(string evidenceRecordPath)
        => new(IsSuccess: true, EvidenceRecordPath: evidenceRecordPath, Problem: null);

    public static ReplayerOutcome Failure(ToolProblem problem)
        => new(IsSuccess: false, EvidenceRecordPath: null, Problem: problem);
}
