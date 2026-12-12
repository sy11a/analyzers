namespace Sy11a.Deps.Cli;

// One finding of the scan's document (case 0011 R-063, R-003): its
// stable key, its rule, its message, whether it is an error or an
// advisory signal, and the platform fields that apply — installed and
// latest version, the CVE ids, the KEV ones, the clock start, the
// deadline, the days left (negative once overdue). A member that does
// not apply to the finding's rule is null and writes nothing. A
// record, because the finding is data with value equality.
internal sealed record ScanFinding(
    string Key,
    string RuleId,
    bool IsError,
    string Message,
    string? InstalledVersion = null,
    string? LatestVersion = null,
    IReadOnlyList<string>? Cves = null,
    IReadOnlyList<string>? Kev = null,
    DateOnly? ClockStart = null,
    DateOnly? Deadline = null,
    int? DaysLeft = null);
