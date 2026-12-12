namespace Sy11a.Deps.Mirror;

// One release of one channel's releases.json (case 0011 R-060): the
// version, the date the SYV0020 clock starts at, whether the release
// lists CVEs at all, the CVE ids — a release whose list crosses the
// KEV feed gets the 0-day span (R-030) — and the runtime versions and
// SDK versions the release carries, so the host rules compare an
// installed runtime with the later patches of its channel and an SDK
// with the later patches of its feature band (plan ruling "SDKs
// compare within their feature band"). A record, because the entry is
// data with value equality.
internal sealed record ReleaseEntry(
    string Version,
    DateOnly Date,
    bool Security,
    IReadOnlyList<string> Cves,
    string? Runtime,
    string? AspNetCore,
    string? WindowsDesktop,
    IReadOnlyList<string> Sdks);
