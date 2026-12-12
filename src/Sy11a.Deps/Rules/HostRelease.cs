namespace Sy11a.Deps.Rules;

// One release of one channel of the release metadata (case 0011
// R-060): its own version, the date a clock may start at, whether it
// lists CVEs at all, the ids — a release whose list crosses the KEV
// feed sets the span to 0 days — the runtime versions it carries,
// framework name -> version, and the SDK versions it carries, so an
// SDK is compared within its feature band (plan ruling "SDKs compare
// within their feature band"). A record, because the release is data
// with value equality.
internal sealed record HostRelease(
    string Version,
    DateOnly Date,
    bool Security,
    IReadOnlyList<string> Cves,
    IReadOnlyDictionary<string, string> Versions,
    IReadOnlyList<string> Sdks);
