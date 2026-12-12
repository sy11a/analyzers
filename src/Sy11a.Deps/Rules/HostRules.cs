using System.Globalization;
using System.Text.RegularExpressions;

namespace Sy11a.Deps.Rules;

// The host comparison itself (case 0011 R-060): each installed runtime
// and SDK of the dotnet root against the release metadata of its
// channel. SYV0020 fires when a later patch of the component's line
// lists CVEs and the deadline its clock set has passed; SYV0021 when
// the channel is past its end-of-support date. The rule ids live here
// — one id, one home — so the rule table quotes them. Every date but
// `today` comes from the metadata, so the comparison stays a pure
// function of its inputs (plan ruling "The clock in tests").
internal static partial class HostRules
{
    // The id of the behind-a-security-patch rule.
    public const string SecurityPatchId = "SYV0020";

    // The id of the past-end-of-support rule.
    public const string EndOfSupportId = "SYV0021";

    // The span of SYV0020: the high one, 7 days, which a listed CVE in
    // KEV cuts to 0 (R-060).
    private const int PatchSpanDays = 7;

    // How many CVE ids the SYV0020 message shows before its ellipsis.
    private const int IdsShown = 5;

    // The shape of a CVE id the rules count: `CVE-`, four digits, a
    // dash and at least four more, and nothing after — `[0-9]`, not
    // `\d`, which also matches non-ASCII digits, and `\z`, not `$`,
    // which also matches before a trailing newline. An id the
    // metadata writes in any other shape is not one the KEV feed or
    // the message would name, so it is neither counted nor shown —
    // a release whose ids all miss counts as having no CVEs. The
    // timeout stays the belt under a pattern that cannot loop.
    [GeneratedRegex("^CVE-[0-9]{4}-[0-9]{4,}\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CveId { get; }

    // The verdict over every installed component, in input order. The
    // channel and KEV copies are the point (as `ReleaseCatalog`
    // freezes its own): a channel key or a CVE id held with another
    // comparer must not answer a lookup the rules make ordinally.
    public static HostVerdict Evaluate(
        IReadOnlyList<HostComponent> installed,
        IReadOnlyDictionary<string, HostChannel> channels,
        IReadOnlySet<string> kevCves,
        DateOnly today)
    {
        IReadOnlyDictionary<string, HostChannel> ordinal =
            new Dictionary<string, HostChannel>(channels, StringComparer.Ordinal);
        IReadOnlySet<string> kev = new HashSet<string>(kevCves, StringComparer.Ordinal);
        List<HostFinding> findings = [];
        List<string> notChecked = [];
        List<string> missingChannels = [];
        foreach (HostComponent component in installed)
        {
            EvaluateComponent(component, ordinal, kev, today, findings, notChecked, missingChannels);
        }

        return new HostVerdict(findings, notChecked, missingChannels);
    }

    // One component, the guards first (R-060): a version the rules
    // cannot parse and a framework the metadata does not carry are
    // named in `NotChecked`, a channel the catalog does not hold in
    // `MissingChannels` — only then do the two rules read it, SYV0020
    // before SYV0021.
    private static void EvaluateComponent(
        HostComponent component,
        IReadOnlyDictionary<string, HostChannel> channels,
        IReadOnlySet<string> kevCves,
        DateOnly today,
        List<HostFinding> findings,
        List<string> notChecked,
        List<string> missingChannels)
    {
        if (!HostVersions.TryParse(component.Version, out Version version))
        {
            notChecked.Add($"{component.Kind} {component.Version}: a prerelease or unrecognised version is not compared");
            return;
        }

        if (!Carries(component.Kind))
        {
            notChecked.Add($"{component.Kind} {component.Version}: a framework the release metadata does not carry is not compared");
            return;
        }

        string channel = HostVersions.ChannelOf(version);
        if (!channels.TryGetValue(channel, out HostChannel? released))
        {
            AddMissing(missingChannels, channel);
            return;
        }

        SecurityPatch(component, version, released, kevCves, today, findings);
        EndOfSupport(component, released, today, findings);
    }

    // Whether the metadata carries the kind at all: the SDK line or
    // one of the three shared frameworks.
    private static bool Carries(string kind)
        => string.Equals(kind, HostInput.Sdk, StringComparison.Ordinal) || HostInput.SharedFrameworks.Contains(kind);

    // A channel the catalog did not carry, once: the verdict names each
    // missing channel, not one line per component of it. The guard is
    // inverted, so the add ends the method (RCS1208).
    private static void AddMissing(List<string> missingChannels, string channel)
    {
        if (missingChannels.Contains(channel))
        {
            return;
        }

        missingChannels.Add(channel);
    }

    // SYV0020 (R-060): the component is behind when the channel holds
    // a later patch of its line that lists CVEs. The clock starts at
    // the earliest such patch's release date, the span is 0 days when
    // any of those CVEs is in KEV and `PatchSpanDays` otherwise, and
    // the finding turns from an advisory signal into the error the day
    // the deadline passes.
    private static void SecurityPatch(
        HostComponent component,
        Version installed,
        HostChannel channel,
        IReadOnlySet<string> kevCves,
        DateOnly today,
        List<HostFinding> findings)
    {
        List<(HostRelease Release, Version Patch, string Text)> later =
            LaterPatches(component.Kind, installed, component.Version, channel.Releases);
        List<HostRelease> behind = Behind(later);
        if (behind.Count is 0)
        {
            return;
        }

        HostRelease start = Earliest(behind);
        List<string> cves = CvesOf(behind);
        List<string> kev = KevOf(cves, kevCves);
        int span = kev.Count is 0 ? PatchSpanDays : 0;
        DateOnly deadline = start.Date.AddDays(span);
        int days = today.DayNumber - deadline.DayNumber;
        findings.Add(new HostFinding(
            SecurityPatchId,
            IsError: days >= 0,
            component.Path,
            PatchMessage(component, channel, later, cves, start, deadline, kev, days),
            InstalledVersion: component.Version,
            LatestVersion: LatestText(later),
            Cves: cves,
            Kev: kev,
            ClockStart: start.Date,
            Deadline: deadline,
            // The days left to the deadline, negative once it passed:
            // the message's "N days overdue" is this field's other
            // sign (R-003, R-063).
            DaysLeft: -days));
    }

    // The later patches that make the component behind: those that
    // list a CVE id of the right shape at all. A later patch
    // without them carries nothing the component still lacks, so
    // it starts no clock.
    private static List<HostRelease> Behind(
        IReadOnlyList<(HostRelease Release, Version Patch, string Text)> later)
    {
        List<HostRelease> behind = [];
        foreach ((HostRelease release, _, _) in later)
        {
            if (release.Security && ListsCve(release))
            {
                behind.Add(release);
            }
        }

        return behind;
    }

    // The later patches of the component's line: only releases whose
    // own version parses are considered — a prerelease in the metadata
    // is as incomparable as one on the host — and each considered
    // release contributes the greatest version of its line that is
    // greater than the installed one, with the metadata's own text.
    // The parsed own version travels with the release, because the
    // SDK side places each release on the channel by it.
    private static List<(HostRelease Release, Version Patch, string Text)> LaterPatches(
        string kind, Version installed, string installedText, IReadOnlyList<HostRelease> releases)
    {
        List<(HostRelease Release, Version Own)> considered = [];
        foreach (HostRelease release in releases)
        {
            if (HostVersions.TryParse(release.Version, out Version own))
            {
                considered.Add((release, own));
            }
        }

        return string.Equals(kind, HostInput.Sdk, StringComparison.Ordinal)
            ? SdkLater(installed, installedText, considered)
            : FrameworkLater(kind, installed, considered);
    }

    // A runtime's later patches: the release's version of that same
    // framework, when it parses and is greater than the installed one.
    private static List<(HostRelease Release, Version Patch, string Text)> FrameworkLater(
        string kind, Version installed, IReadOnlyList<(HostRelease Release, Version Own)> considered)
    {
        List<(HostRelease Release, Version Patch, string Text)> later = [];
        foreach ((HostRelease release, _) in considered)
        {
            if (release.Versions.TryGetValue(kind, out string? patch)
                && HostVersions.TryParse(patch, out Version parsed)
                && parsed > installed)
            {
                later.Add((release, parsed, patch));
            }
        }

        return later;
    }

    // An SDK's later patches, decided per release rather than once
    // for the whole component (plan ruling "SDKs compare within
    // their feature band"): a release the band still reaches — its
    // own version at or before the band's end, the last release
    // that lists an SDK of the band — qualifies with its greatest
    // SDK of the band above the installed one; a release past both
    // the band's end and the shipping release qualifies with its
    // greatest SDK of any band above it, the plan's "a band no
    // later release carries is compared with the channel's latest
    // SDK" applied to the releases the band no longer reaches. A
    // band that ends in a non-security release (8.0.8 carrying the
    // last 2xx) still flags through the security releases after it.
    // The shipping release itself is never past the band's end, so
    // the other bands it lists that day (10.0.7 shipping 10.0.107
    // with 10.0.201) are the same patch day, not a later patch.
    private static List<(HostRelease Release, Version Patch, string Text)> SdkLater(
        Version installed, string installedText, IReadOnlyList<(HostRelease Release, Version Own)> considered)
    {
        int band = HostVersions.BandOf(installed);
        (HostRelease Release, Version Own)? shipping = ShippingRelease(considered, installedText);
        Version? bandEnd = BandEnd(considered, installed, band, shipping);
        List<(HostRelease Release, Version Patch, string Text)> later = [];
        foreach ((HostRelease release, Version own) in considered)
        {
            if (SdkPatch(release, own, installed, band, bandEnd, shipping?.Own) is { } sdk)
            {
                later.Add((release, sdk.Patch, sdk.Text));
            }
        }

        return later;
    }

    // One release's best SDK for the comparison: the greatest
    // version above the installed one that the release's stretch
    // of the channel allows — of the installed band at or before
    // the band's end, of any band past both the band's end and the
    // shipping release — null when none qualifies. A release at or
    // before the shipping one when no band end stands belongs to
    // neither stretch: the band rule has no end to reach it, and
    // the any-band rule starts only past the shipping release.
    // The any-band stretch carries a limit: it still compares only
    // versions above the installed one, so a channel that goes on
    // only in a band lower than the installed SDK's is not
    // compared — a layout Microsoft does not ship, so the gap is
    // the accepted behaviour.
    private static (Version Patch, string Text)? SdkPatch(
        HostRelease release,
        Version own,
        Version installed,
        int band,
        Version? bandEnd,
        Version? shipping)
    {
        if (bandEnd is { } end)
        {
            return BestSdk(release, installed, own <= end ? band : null);
        }

        if (shipping is { } anchor && own <= anchor)
        {
            return null;
        }

        return BestSdk(release, installed, band: null);
    }

    // The release's greatest SDK above the installed one — a
    // release listing several SDKs is behind through its newest
    // qualifying one — of the given band only while the band rule
    // stretches to the release. Null when none qualifies.
    private static (Version Patch, string Text)? BestSdk(HostRelease release, Version installed, int? band)
    {
        (Version Patch, string Text)? best = null;
        foreach (string sdk in release.Sdks)
        {
            if (HostVersions.TryParse(sdk, out Version parsed)
                && (band is null || HostVersions.BandOf(parsed) == band)
                && parsed > installed
                && (best is null || parsed > best.Value.Patch))
            {
                best = (parsed, sdk);
            }
        }

        return best;
    }

    // The installed band's end on the channel (plan ruling "SDKs
    // compare within their feature band"): with a shipping
    // release, the greatest own version of a considered release
    // after it that lists an SDK of the band — where the channel
    // stopped patching the band; without one, there is no anchor
    // to measure after, so the greatest own version of a
    // considered release listing an SDK of the band greater than
    // the installed one. Null when no release matches, so no
    // release answers the band rule and every release past the
    // shipping one — or every release when there is none — answers
    // the any-band rule.
    private static Version? BandEnd(
        IReadOnlyList<(HostRelease Release, Version Own)> considered,
        Version installed,
        int band,
        (HostRelease Release, Version Own)? shipping)
    {
        return shipping is { } anchor
            ? LatestBandAfter(considered, anchor.Own, band)
            : LatestBandAbove(considered, installed, band);
    }

    // The release the installed SDK shipped with: the considered
    // release whose SDKs list the installed version's own text,
    // the anchor the band's end measures later releases from —
    // null when no release lists it.
    private static (HostRelease Release, Version Own)? ShippingRelease(
        IReadOnlyList<(HostRelease Release, Version Own)> considered, string installed)
    {
        foreach ((HostRelease release, Version own) in considered)
        {
            if (ListsInstalled(release, installed))
            {
                return (release, own);
            }
        }

        return null;
    }

    // Whether the release's SDKs list the installed version
    // exactly, ordinal: the metadata writes the same `X.Y.Z` the
    // host does, so no parsing stands between the two texts.
    private static bool ListsInstalled(HostRelease release, string installed)
        => ListsAny(release.Sdks, sdk => string.Equals(sdk, installed, StringComparison.Ordinal));

    // The band's end with an anchor: the greatest own version of a
    // considered release after the shipping one that lists an SDK
    // of the band — the channel went on patching the band up to
    // there, whatever it shipped before the anchor.
    private static Version? LatestBandAfter(
        IReadOnlyList<(HostRelease Release, Version Own)> considered, Version shipping, int band)
    {
        Version? end = null;
        foreach ((HostRelease release, Version own) in considered)
        {
            if (own > shipping && ListsBand(release, band) && (end is null || own > end))
            {
                end = own;
            }
        }

        return end;
    }

    // The band's end without an anchor: the greatest own version
    // of a considered release listing an SDK of the band greater
    // than the installed one.
    private static Version? LatestBandAbove(
        IReadOnlyList<(HostRelease Release, Version Own)> considered, Version installed, int band)
    {
        Version? end = null;
        foreach ((HostRelease release, Version own) in considered)
        {
            if (ListsBandAbove(release, installed, band) && (end is null || own > end))
            {
                end = own;
            }
        }

        return end;
    }

    // Whether the release lists an SDK of the band greater than the
    // installed one: without an anchor, only such a release says
    // the channel went on patching the band.
    private static bool ListsBandAbove(HostRelease release, Version installed, int band)
    {
        return ListsAny(release.Sdks, sdk => HostVersions.TryParse(sdk, out Version parsed)
            && HostVersions.BandOf(parsed) == band
            && parsed > installed);
    }

    // Whether the release's SDKs carry an SDK of the band at all.
    private static bool ListsBand(HostRelease release, int band)
    {
        return ListsAny(release.Sdks, sdk => HostVersions.TryParse(sdk, out Version parsed)
            && HostVersions.BandOf(parsed) == band);
    }

    // The release the clock starts at: the earliest-dated of the
    // behind patches, the first of them on a tie — the document's own
    // order decides what "first" means.
    private static HostRelease Earliest(IReadOnlyList<HostRelease> behind)
    {
        HostRelease earliest = behind[0];
        foreach (HostRelease release in behind)
        {
            if (release.Date < earliest.Date)
            {
                earliest = release;
            }
        }

        return earliest;
    }

    // The text of the latest of the later versions: the message says
    // what the component is behind in the form the document stated it.
    private static string LatestText(IReadOnlyList<(HostRelease Release, Version Patch, string Text)> later)
    {
        (Version patch, string text) = (later[0].Patch, later[0].Text);
        foreach ((HostRelease _, Version entryPatch, string entryText) in later)
        {
            if (entryPatch > patch)
            {
                (patch, text) = (entryPatch, entryText);
            }
        }

        return text;
    }

    // The CVE ids of the behind patches, each once, in first-seen
    // order: a fix repeated in a later patch of the same channel must
    // not count twice, and an id outside the CVE shape is neither
    // counted nor shown.
    private static List<string> CvesOf(IReadOnlyList<HostRelease> behind)
    {
        List<string> cves = [];
        foreach (HostRelease release in behind)
        {
            foreach (string cve in release.Cves)
            {
                if (CveId.IsMatch(cve) && !cves.Contains(cve))
                {
                    cves.Add(cve);
                }
            }
        }

        return cves;
    }

    // Whether the release lists even one id of the CVE shape: the
    // count `Behind` asks for id by id, so a release whose ids
    // all miss counts as having no CVEs.
    private static bool ListsCve(HostRelease release)
        => ListsAny(release.Cves, static cve => CveId.IsMatch(cve));

    // Whether any of a release's texts — SDK versions and CVE ids, the
    // two lists the comparison asks about — matches: one loop behind the
    // `Lists*` questions, the match itself each caller's.
    private static bool ListsAny(IReadOnlyList<string> values, Func<string, bool> matches)
    {
        foreach (string value in values)
        {
            if (matches(value))
            {
                return true;
            }
        }

        return false;
    }

    // The CVEs of the behind patches the KEV feed pins: they set the
    // span to 0 days, and the message names them.
    private static List<string> KevOf(IReadOnlyList<string> cves, IReadOnlySet<string> kevCves)
    {
        List<string> kev = [];
        foreach (string cve in cves)
        {
            if (kevCves.Contains(cve))
            {
                kev.Add(cve);
            }
        }

        return kev;
    }

    // The SYV0020 message: what the component is behind, the CVEs it
    // is behind on — the first ids and an ellipsis when more follow —
    // the clock the deadline came from, and where today stands in it.
    private static string PatchMessage(
        HostComponent component,
        HostChannel channel,
        IReadOnlyList<(HostRelease Release, Version Patch, string Text)> later,
        IReadOnlyList<string> cves,
        HostRelease start,
        DateOnly deadline,
        IReadOnlyList<string> kev,
        int days)
    {
        return $"{component.Kind} {component.Version} is behind {LatestText(later)} (channel {channel.Channel}): "
            + string.Create(
                CultureInfo.InvariantCulture,
                $"{cves.Count} CVEs in later patches ({Ids(cves)}); ")
            + $"clock from {Date(start.Date)} ({start.Version}), deadline {Date(deadline)}, {Tail(days)}"
            + KevSuffix(kev);
    }

    // The CVE ids the message shows: the first `IdsShown` and an
    // ellipsis when more follow — the line names the count, so the
    // list is a sample, not the whole ledger.
    private static string Ids(IReadOnlyList<string> cves)
    {
        return cves.Count > IdsShown
            ? $"{string.Join(", ", cves.Take(IdsShown))}, …"
            : string.Join(", ", cves);
    }

    // Where today stands against the deadline: the days overdue on and
    // after it, the days left before.
    private static string Tail(int days)
    {
        if (days >= 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{days} days overdue");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{-days} days left");
    }

    // The KEV tail of the SYV0020 message, empty when no listed CVE
    // is in the feed.
    private static string KevSuffix(IReadOnlyList<string> kev)
        => kev.Count is 0 ? string.Empty : $"; in CISA KEV: {string.Join(", ", kev)}";

    // SYV0021 (R-060): the channel's end-of-support date, windowed and
    // worded through `SupportWindow` — the one window and the one
    // wording the host rules and the framework rules share: the error
    // on and after the date, the advisory signal with the days left
    // inside it, silence further out.
    private static void EndOfSupport(
        HostComponent component, HostChannel channel, DateOnly today, List<HostFinding> findings)
    {
        if (SupportWindow.Of(channel.EndOfSupport, today) is not { } signal)
        {
            return;
        }

        findings.Add(new HostFinding(
            EndOfSupportId,
            IsError: signal.Past,
            component.Path,
            SupportWindow.Message($"{component.Kind} {component.Version}: channel {channel.Channel}", signal),
            // The clock of an end-of-support finding starts at the
            // date itself, and its deadline is the same date (R-003,
            // R-063).
            InstalledVersion: component.Version,
            ClockStart: signal.Date,
            Deadline: signal.Date,
            DaysLeft: signal.DaysLeft));
    }

    // One date as the messages state it: `yyyy-MM-dd`, invariant — the
    // same shape the metadata's own dates wear.
    private static string Date(DateOnly date)
        => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
