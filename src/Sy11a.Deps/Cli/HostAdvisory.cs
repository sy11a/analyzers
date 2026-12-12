namespace Sy11a.Deps.Cli;

// One host advisory (case 0011 R-060, R-063 as amended, PR #1020):
// the kind the report lists it under, the key the scan's document
// gives it, and the message both carry — the root the run checked and
// the installations it did not, or a runtime-only install whose SDK
// list came back empty. A record, because the advisory is data with
// value equality.
internal sealed record HostAdvisory(string Kind, string Key, string Message);
