namespace Sy11a.Catalog.Cli;

internal sealed class RepoAuditResult
{
    public string Status { get; }
    public int Projects { get; }
    public int RemovedSeverityLines { get; }
    public int FindingCount { get; }
    public List<string> Errors { get; }
    public string? TempRoot { get; }
    public string? CopyRoot { get; }

    public RepoAuditResult(string status, int projects, int removedSeverityLines,
        int findingCount, List<string> errors, string? tempRoot, string? copyRoot)
    {
        Status = status;
        Projects = projects;
        RemovedSeverityLines = removedSeverityLines;
        FindingCount = findingCount;
        Errors = errors;
        TempRoot = tempRoot;
        CopyRoot = copyRoot;
    }
}