namespace Sy11a.Deps.Rules;

// One finding of the host comparison (case 0011 R-060): the rule id
// (SYV0020, SYV0021), whether it fails the gate or is an advisory
// signal (R-004), the installed component's path, and the message.
// The fields beyond the four are the finding's own clock and versions
// (R-003), carried structured for the scan's document (R-063): the
// installed version and the latest one it is behind (SYV0020), the CVE
// ids of the patches it lacks and those of them CISA KEV pins, the
// date the clock started at, the deadline it must be fixed by, and
// the days left to it (negative once overdue). A rule that does not
// read a field leaves it null; the report reads only the message, so
// `host` and `check` print exactly as before. A record, because the
// finding is data with value equality.
internal sealed record HostFinding(
    string RuleId,
    bool IsError,
    string Path,
    string Message,
    string? InstalledVersion = null,
    string? LatestVersion = null,
    IReadOnlyList<string>? Cves = null,
    IReadOnlyList<string>? Kev = null,
    DateOnly? ClockStart = null,
    DateOnly? Deadline = null,
    int? DaysLeft = null);
