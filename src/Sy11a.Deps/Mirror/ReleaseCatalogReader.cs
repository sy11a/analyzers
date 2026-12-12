using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sy11a.Gate;

namespace Sy11a.Deps.Mirror;

// The mirror's documents as one `ReleaseCatalog` (case 0011 slice
// 1.3): the release index names the channels, each requested channel
// the index lists becomes one `ChannelReleases` through
// `MirrorSources.Channel`, and the KEV feed becomes the set of CVE
// ids. Every document goes through the store's bound `ReadDocument`
// (review 1.2-r2, item N2) and is disposed before `Load` answers. A
// channel the index does not list, an index entry
// `MirrorSources.Channel` refuses, or a source whose read is not
// `Present` is one problem and no entry — `<channel>: no mirror
// source for the channel` or `<source id>: <reason>` — and downloaded
// text a problem may quote goes through `ShownText` (review 1.2-r1,
// item 7). The one lenience: an extra channel a caller asks for
// leniently that the index does not list adds no problem and no entry
// (plan ruling "Target frameworks without a build" — the mirror may
// be older than the framework); every other miss, of an extra or of
// a plainly requested channel, is the problem it always was.
// No value of any document throws: a member that is missing
// or JSON null reads as absent, and a member that is present with the
// wrong kind or shape is itself one problem that withholds the
// channel whole (review 1.3-r1, item 2) — metadata the gate cannot
// read must not read as absent. Partial because the GeneratedRegex
// source generator needs the partial declaration.
internal static partial class ReleaseCatalogReader
{
    // The most problems one source may add, so a hostile file cannot buy unbounded output.
    internal const int MaxProblemsPerSource = 100;

    // The catalog of the channels the caller named, in the order they
    // were named; the KEV feed is read for every catalog, because its
    // set is what turns a listed CVE into a 0-day span wherever the
    // rules find one.
    public static ReleaseCatalog Load(MirrorStore store, IReadOnlyCollection<string> channels)
        => Load(store, channels, []);

    // The same read with extra channels: a caller that asks for a
    // channel leniently — `check`'s target frameworks — gets the one
    // lenience of the class comment, an extra the index does not list
    // being no problem and no entry, so the rules that asked answer
    // its absence as not checked; nothing else changes, for an extra
    // the index does list reads whole or not at all like any
    // requested channel (R-022).
    public static ReleaseCatalog Load(
        MirrorStore store,
        IReadOnlyCollection<string> channels,
        IReadOnlyCollection<string> extraChannels)
    {
        List<string> problems = [];
        IReadOnlyDictionary<string, ChannelReleases> released = ReadChannels(store, channels, extraChannels, problems);
        IReadOnlySet<string> kev = ReadKevCves(store, problems);
        return new ReleaseCatalog(released, kev, problems);
    }

    // The requested channels, keyed by the requested name, then the
    // extras after them. The index is read once, bound, and every
    // channel is matched against the listing of that one read — a
    // second read could see bytes a concurrent update swapped in.
    // Each channel is read once: an extra a requested channel already
    // names is the requested one's — the strict read owns the channel
    // whole (R-022), its refusal included — and a repeat inside the
    // extras asks nothing new.
    private static IReadOnlyDictionary<string, ChannelReleases> ReadChannels(
        MirrorStore store,
        IReadOnlyCollection<string> requested,
        IReadOnlyCollection<string> extraChannels,
        List<string> problems)
    {
        Dictionary<string, ChannelReleases> channels = [with(StringComparer.Ordinal)];
        using MirrorDocument index = store.ReadDocument(MirrorSources.ReleaseIndex);
        IReadOnlyList<(string Channel, string Url)>? listed = Listed(index, problems);
        foreach (string channel in requested)
        {
            ReadChannel(store, channel, listed, extra: false, channels, problems);
        }

        HashSet<string> read = new(requested, StringComparer.Ordinal);
        foreach (string channel in extraChannels)
        {
            if (read.Add(channel))
            {
                ReadChannel(store, channel, listed, extra: true, channels, problems);
            }
        }

        return channels;
    }

    // The channels the index lists, or null when the index is not
    // `Present`: the index's own problem goes to the list here, and
    // every requested channel then reads as one the index does not
    // list.
    private static IReadOnlyList<(string Channel, string Url)>? Listed(MirrorDocument index, List<string> problems)
    {
        if (index.Read is MirrorRead.Present && index.Document is { } document)
        {
            return MirrorSources.ListedChannels(document);
        }

        problems.Add(ReadProblem(MirrorSources.ReleaseIndex, index.Read));
        return null;
    }

    // One channel, requested or extra: its entry in the index, the
    // source that entry names, and that source's document as
    // `ChannelReleases`. The one place an extra is treated
    // differently is the index not listing the channel at all (the
    // class comment's lenience); an entry the index does list but
    // `MirrorSources.Channel` refuses is still one problem — the
    // index names the channel, so the mirror is broken, not older —
    // and so is a source that does not read `Present`, or a document
    // one of whose members is present with the wrong shape: the
    // catalog fails closed on that channel, it never reads a channel
    // from another channel's file.
    private static void ReadChannel(
        MirrorStore store,
        string channel,
        IReadOnlyList<(string Channel, string Url)>? listed,
        bool extra,
        Dictionary<string, ChannelReleases> into,
        List<string> problems)
    {
        if (IndexEntry(listed, channel) is not { } entry)
        {
            // Not listed — or the index did not read, whose own
            // problem is already in the list, so no extra slips past
            // a broken mirror. The lenience answers an extra with
            // silence and no entry, for the rules that asked name
            // the channel not checked; a requested channel keeps the
            // refusal it always had (R-022).
            if (!extra)
            {
                problems.Add(MirrorErrors.NoSource(channel));
            }

            return;
        }

        MirrorSource? source = MirrorSources.Channel(entry.Channel, entry.Url);
        if (source is null)
        {
            problems.Add(MirrorErrors.NoSource(channel));
            return;
        }

        using MirrorDocument document = store.ReadDocument(source);
        if (document.Read is not MirrorRead.Present || document.Document is not { } json)
        {
            problems.Add(ReadProblem(source, document.Read));
            return;
        }

        if (ChannelDocument(channel, source, json, problems) is not { } releases)
        {
            return;
        }

        into[channel] = releases;
    }

    // The index entry of one requested channel, the first that names
    // it: an index that lists a channel twice keeps the first, as the
    // download slice did.
    private static (string Channel, string Url)? IndexEntry(
        IReadOnlyList<(string Channel, string Url)>? listed, string channel)
    {
        if (listed is null)
        {
            return null;
        }

        foreach ((string named, string url) in listed)
        {
            if (string.Equals(named, channel, StringComparison.Ordinal))
            {
                return (named, url);
            }
        }

        return null;
    }

    // True once the source whose read started when the list held
    // `before` problems has added `MaxProblemsPerSource` of its own
    // (review 869-r2): the one closing line — "<id>: unreadable:
    // more problems not listed" — is added here, and every loop that
    // reads the source stops on true, so the rest of a hostile file
    // is not walked. Once only: a later loop that finds the budget
    // already spent meets the line in the scan of the source's own
    // segment — never longer than the cap — and adds nothing.
    internal static bool Capped(List<string> problems, int before, string sourceId)
    {
        if (problems.Count - before < MaxProblemsPerSource)
        {
            return false;
        }

        string line = $"{sourceId}: unreadable: more problems not listed";
        for (int i = before; i < problems.Count; i++)
        {
            if (problems[i] == line)
            {
                return true;
            }
        }

        problems.Add(line);
        return true;
    }

    // The CVE ids of the KEV feed, ordinal. A feed that does not read
    // `Present` is one problem and an empty set: whether a CVE is
    // exploited is never guessed, so without the feed no span
    // shortens. A KEV id does carry a clock of its own — it shortens
    // a listed CVE's span to 0 — so a `Present` document whose shape
    // the gate cannot read (no `vulnerabilities` array, an entry that
    // is not an object, a `cveID` present with another kind) is one
    // problem and the empty set too (reviews 1.3-r1, item 11; 1.3-r2,
    // item N2): a drifted feed must not lengthen deadlines the way a
    // skipped id would.
    private static IReadOnlySet<string> ReadKevCves(MirrorStore store, List<string> problems)
    {
        int before = problems.Count;
        using MirrorDocument kev = store.ReadDocument(MirrorSources.Kev);
        if (kev.Read is not MirrorRead.Present || kev.Document is not { } document)
        {
            problems.Add(ReadProblem(MirrorSources.Kev, kev.Read));
            return new HashSet<string>(StringComparer.Ordinal);
        }

        JsonElement root = document.RootElement;
        if (root.ValueKind is not JsonValueKind.Object
            || !root.TryGetProperty("vulnerabilities", out JsonElement vulnerabilities)
            || vulnerabilities.ValueKind is not JsonValueKind.Array)
        {
            problems.Add($"{MirrorSources.Kev.Id}: unreadable: no vulnerabilities array");
            return new HashSet<string>(StringComparer.Ordinal);
        }

        return KevCves(vulnerabilities, problems, before);
    }

    // The `cveID` strings of the feed's `vulnerabilities` entries: a
    // `cveID` that is missing or null carries no id, and an entry that
    // is not an object, or a `cveID` present with another kind, makes
    // the feed unreadable — one problem and the empty set, as the
    // missing array does (review 1.3-r2, item N2).
    private static IReadOnlySet<string> KevCves(
        JsonElement vulnerabilities, List<string> problems, int before)
    {
        HashSet<string> cves = [with(StringComparer.Ordinal)];
        foreach (JsonElement entry in vulnerabilities.EnumerateArray())
        {
            // The feed's budget is spent (review 869-r2): stop here,
            // the empty set like any unreadable feed.
            if (Capped(problems, before, MirrorSources.Kev.Id))
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }

            if (entry.ValueKind is not JsonValueKind.Object)
            {
                problems.Add($"{MirrorSources.Kev.Id}: unreadable: vulnerabilities entry");
                return new HashSet<string>(StringComparer.Ordinal);
            }

            if (!entry.TryGetProperty("cveID", out JsonElement id) || id.ValueKind is JsonValueKind.Null)
            {
                continue;
            }

            if (id.ValueKind is not JsonValueKind.String)
            {
                problems.Add($"{MirrorSources.Kev.Id}: unreadable: cveID");
                return new HashSet<string>(StringComparer.Ordinal);
            }

            if (id.GetString() is { Length: > 0 } cve)
            {
                cves.Add(cve);
            }
        }

        return cves;
    }

    // One source that did not read `Present`, in the form the
    // freshness check reports the same verdicts: the id, then the
    // reason. The reason of an unreadable pair may quote the
    // sidecar's own url — downloaded data — so it goes through
    // `ShownText.Of` before the line (review 1.2-r1, item 7).
    private static string ReadProblem(MirrorSource source, MirrorRead read)
    {
        return read switch
        {
            MirrorRead.Missing => $"{source.Id}: missing",
            MirrorRead.Unreadable unreadable => $"{source.Id}: unreadable: {ShownText.Of(unreadable.Reason)}",
            _ => $"{source.Id}: unreadable: unknown state",
        };
    }

    // Where a member of the wrong shape lands: the source whose file
    // is being read, the label that names the release the member
    // belongs to — `release <version>` when the document stated a
    // version the gate can read, `releases[<index>]` when it did not,
    // for a release whose own version is empty or unreadable must not
    // leave its problems without a release to find (review 1.3-r4,
    // item R4-4); the empty string at the root, where no release
    // names the problem — the catalog's problem list — and the count
    // the list held when this source's read started, the budget
    // `Capped` counts against (review 869-r2).
    private readonly record struct MemberFaults(
        MirrorSource Source, string Release, List<string> Problems, int Before)
    {
        // One unreadable member, in the form the other mirror problems
        // use: the id, the member, and the release it belongs to, so
        // the operator can find it. The caller builds `Release`, and a
        // version it quotes has already gone through `ShownText`
        // (review 1.2-r1, item 7).
        public void Unreadable(string member)
        {
            Problems.Add(Release.Length is 0
                ? $"{Source.Id}: unreadable: {member}"
                : $"{Source.Id}: unreadable: {member} of {Release}");
        }
    }

    // One member of a channel file, the shape every read below asks for
    // (review 1.3-r1, item 2): a member that is missing or JSON null is
    // absent — false, no fault — and one that is present with a kind the
    // read does not take is itself one problem under the member's name,
    // the label every caller faults with, and false too: metadata the
    // gate cannot read must not read as absent.
    private static bool TryMember(
        JsonElement element, string name, Func<JsonValueKind, bool> kind, MemberFaults faults, out JsonElement member)
    {
        if (element.ValueKind is not JsonValueKind.Object)
        {
            member = default;
            return false;
        }

        if (!element.TryGetProperty(name, out member) || member.ValueKind is JsonValueKind.Null)
        {
            return false;
        }

        if (kind(member.ValueKind))
        {
            return true;
        }

        faults.Unreadable(name);
        return false;
    }

    // One channel document as `ChannelReleases`, or null when any
    // member the catalog reads is present with the wrong kind or
    // shape: that is one problem per member and no entry at all —
    // whole or nothing, as for a source that does not read `Present`
    // (review 1.3-r1, item 2). The `releases` array is the source's
    // required array, so a `Present` document holds it; the members
    // are still read as absent when they are missing or null, because
    // the store vouches for the pair, not for one member's presence.
    // The source's problems are bounded by `MaxProblemsPerSource`: a
    // hostile file gets the cap's one closing line and no entry, like
    // any other problem (review 869-r2).
    private static ChannelReleases? ChannelDocument(
        string channel, MirrorSource source, JsonDocument document, List<string> problems)
    {
        int before = problems.Count;
        JsonElement root = document.RootElement;
        DateOnly? endOfSupport = DateAt(
            root, "eol-date", new MemberFaults(source, string.Empty, problems, before));
        IReadOnlyList<ReleaseEntry> releases = Releases(source, root, problems, before);
        return problems.Count == before ? new ChannelReleases(channel, endOfSupport, releases) : null;
    }

    // The shape of every version the host rules parse: a release's
    // own `release-version`, a component's `version` (`runtime`,
    // `aspnetcore-runtime`, `windowsdesktop`) and an SDK's (`sdk`,
    // `sdks[]`) — `X.Y.Z` of ASCII digits — `[0-9]`, not `\d`, which
    // also matches non-ASCII digits — or `X.Y.Z-<suffix>`, whose
    // suffix keeps a prerelease (`8.0.0-rc.1.24431.7`) readable, and
    // the rules keep ignoring it, as they did. A part is one to nine
    // digits, so it always fits the int the rules parse into — a
    // longer digit run does not exist in real metadata. `\z`, not
    // `$`, which also matches before a trailing newline. The rules
    // skip what they cannot parse, so the reader must refuse a
    // version like `v8.0.9`, `8.0` or `8.0.99999999999` before it
    // reaches them, or the stated release or component silently
    // vanishes — a security release among them — and `host` reports
    // clean (ruling R3-1); the mirror may not name the rules, so the
    // shape lives here beside their parser. The timeout stays the
    // belt under a pattern that cannot loop.
    [GeneratedRegex("^[0-9]{1,9}\\.[0-9]{1,9}\\.[0-9]{1,9}(?:-[0-9A-Za-z.-]+)?\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex VersionPattern { get; }

    // The channel's releases, in the document's order; an entry that
    // is not an object is a problem that withholds the channel whole,
    // and a `release-date` that is missing or null is skipped — its
    // clock could not start — while a member that is present with
    // another shape is a problem instead: a release the document
    // states but cannot read must not read as absent (reviews 1.3-r1,
    // item 2; 1.3-r2, item N2; ruling R3-1). The loop also stops when
    // the source's problem budget is spent: one closing line, and the
    // rest of the file is not walked (review 869-r2).
    private static IReadOnlyList<ReleaseEntry> Releases(
        MirrorSource source, JsonElement root, List<string> problems, int before)
    {
        if (root.ValueKind is not JsonValueKind.Object
            || !root.TryGetProperty("releases", out JsonElement array)
            || array.ValueKind is not JsonValueKind.Array)
        {
            return [];
        }

        List<ReleaseEntry> releases = [];
        int index = -1;
        // Not `array[index]`: the indexer is quadratic on an array of objects.
        foreach (JsonElement entry in array.EnumerateArray())
        {
            // The source's budget is spent (review 869-r2): one
            // closing line, and the rest of the file is not walked.
            if (Capped(problems, before, source.Id))
            {
                break;
            }

            index++;
            string position = string.Create(CultureInfo.InvariantCulture, $"releases[{index}]");
            if (EntryAt(source, entry, position, problems, before) is { } release)
            {
                releases.Add(release);
            }
        }

        return releases;
    }

    // One entry of the `releases` array at `position`, or null when
    // the entry is a problem or its `release-date` is absent, null or
    // a problem — the entry `Releases` skips. `position` is the label
    // the entry's faults fall back to when its own version does not
    // read.
    private static ReleaseEntry? EntryAt(
        MirrorSource source, JsonElement entry, string position, List<string> problems, int before)
    {
        if (entry.ValueKind is not JsonValueKind.Object)
        {
            new MemberFaults(source, position, problems, before).Unreadable("releases entry");
            return null;
        }

        // The one read of `release-version` (review 1.3-r5, item
        // R5-1): `CheckVersionShape` returns the string, so the
        // faults of this release and the entry's own version come
        // from the same read. The faults name the release by its
        // version when the read gave one, by its position in the
        // array when it did not — empty, unreadable, absent — so
        // the operator can always find the release the problem
        // belongs to (review 1.3-r4, item R4-4). A member missing
        // or JSON null stays absent, as before.
        MemberFaults byPosition = new(source, position, problems, before);
        string? stated = CheckVersionShape(entry, "release-version", "release-version", byPosition);
        MemberFaults faults = stated is null
            ? byPosition
            : new MemberFaults(source, $"release {ShownText.Of(stated)}", problems, before);
        string version = stated ?? string.Empty;

        return DateAt(entry, "release-date", faults) is { } date
            ? Release(entry, date, version, faults)
            : null;
    }

    // One release whose date parsed; every member read below is
    // absent or a problem, never silently the wrong value (review
    // 1.3-r1, item 2). The version is the entry's own read from
    // `EntryAt`, passed in so no member is read twice.
    private static ReleaseEntry Release(JsonElement entry, DateOnly date, string version, MemberFaults faults)
    {
        return new ReleaseEntry(
            version,
            date,
            BoolAt(entry, "security", faults),
            Cves(entry, faults),
            VersionAt(entry, "runtime", faults),
            VersionAt(entry, "aspnetcore-runtime", faults),
            VersionAt(entry, "windowsdesktop", faults),
            Sdks(entry, faults));
    }

    // The CVE ids the release lists, in the document's order; an
    // entry without a `cve-id` carries none, and a `cve-list` entry
    // that is not an object, or a `cve-list` or `cve-id` that is
    // present with the wrong kind, is a problem (reviews 1.3-r1,
    // item 2; 1.3-r2, item N2). The ids are no version to parse, so
    // they read through the plain `StringAt`, unchecked.
    private static IReadOnlyList<string> Cves(JsonElement entry, MemberFaults faults)
    {
        if (!TryMember(entry, "cve-list", static kind => kind is JsonValueKind.Array, faults, out JsonElement list))
        {
            return [];
        }

        return StringsOf(list, "cve-list", static (element, at) => StringAt(element, "cve-id", at), faults);
    }

    // The SDK versions of one release: `sdks[].version`, and — a
    // release old enough to predate the array — the one `sdk.version`
    // instead. An `sdks` entry that is not an object, an `sdks` or
    // `sdk` that is present with the wrong kind, or a `version`
    // present with another kind or as a string `VersionPattern`
    // refuses — faulting `sdks.version` or `sdk.version`, the full
    // label (review 1.3-r4, item R4-3) — is a problem like any member
    // (reviews 1.3-r1, item 2; 1.3-r2, item N2; ruling R3-1).
    private static IReadOnlyList<string> Sdks(JsonElement entry, MemberFaults faults)
    {
        // A `sdks` present with the wrong kind faulted above and withholds
        // the list; only a member absent or JSON null falls through to the
        // one `sdk` of a release old enough to predate the array. "Absent"
        // and "wrong kind" are told apart by the problem count alone: the
        // fall-through relies on `MemberFaults.Unreadable` adding exactly
        // one problem, so a wrong kind leaves the count above `before`.
        int before = faults.Problems.Count;
        if (!TryMember(entry, "sdks", static kind => kind is JsonValueKind.Array, faults, out JsonElement array))
        {
            return faults.Problems.Count == before ? SdkOf(entry, faults) : [];
        }

        return StringsOf(
            array, "sdks", static (element, at) => CheckVersionShape(element, "version", "sdks.version", at), faults);
    }

    // The one `sdk.version` a release old enough to predate the
    // `sdks` array carries.
    private static IReadOnlyList<string> SdkOf(JsonElement entry, MemberFaults faults)
    {
        if (!TryMember(entry, "sdk", static kind => kind is JsonValueKind.Object, faults, out JsonElement sdk))
        {
            return [];
        }

        return CheckVersionShape(sdk, "version", "sdk.version", faults) is { } version ? [version] : [];
    }

    // The string members of a channel file's array (`cve-list`,
    // `sdks`), in order, each entry read once by the reader the
    // caller names: an entry that is not an object, or a member that
    // is present with other than the kind it must be, is a problem,
    // not a skip — an id or version the document states must not
    // disappear (reviews 1.3-r1, item 2; 1.3-r2, item N2). The
    // readers are `StringAt` for the ids of `cve-list`, which are no
    // version to parse, and `CheckVersionShape` for the versions of
    // `sdks`, which faults a string `VersionPattern` refuses under
    // its full label too (rulings R3-1, R4-3) — the difference lives
    // in the reader, not a flag of this loop (review 1.3-r5, item
    // R5-2). The loop stops when the source's problem budget is
    // spent: one closing line, and the rest of the array is not
    // walked (review 869-r2).
    private static IReadOnlyList<string> StringsOf(
        JsonElement array,
        string arrayName,
        Func<JsonElement, MemberFaults, string?> read,
        MemberFaults faults)
    {
        List<string> values = [];
        foreach (JsonElement member in array.EnumerateArray())
        {
            // The source's budget is spent (review 869-r2): one
            // closing line, and the rest of the array is not walked.
            if (Capped(faults.Problems, faults.Before, faults.Source.Id))
            {
                break;
            }

            if (member.ValueKind is not JsonValueKind.Object)
            {
                faults.Unreadable($"{arrayName} entry");
                continue;
            }

            if (read(member, faults) is { Length: > 0 } value)
            {
                values.Add(value);
            }
        }

        return values;
    }

    // One date member of releases.json, `yyyy-MM-dd` exactly,
    // invariant: null when the member is missing or null — the
    // end-of-support clock and a release's clock never start on a
    // date the document did not state — and a problem when it is
    // present with another shape, for that is a date the document
    // stated but the gate cannot read (review 1.3-r1, item 2).
    private static DateOnly? DateAt(JsonElement element, string name, MemberFaults faults)
    {
        if (!TryMember(element, name, static kind => kind is JsonValueKind.String, faults, out JsonElement member))
        {
            return null;
        }

        if (DateOnly.TryParseExact(
                member.GetString(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly date))
        {
            return date;
        }

        faults.Unreadable(name);
        return null;
    }

    // One bool member: false when missing or null, and a problem when
    // present with another kind — a release the document does not mark
    // is not a security release, but one it cannot mark must not read
    // as unmarked (review 1.3-r1, item 2).
    private static bool BoolAt(JsonElement element, string name, MemberFaults faults)
    {
        if (!TryMember(element, name, static kind => kind is JsonValueKind.True or JsonValueKind.False, faults, out JsonElement member))
        {
            return false;
        }

        return member.ValueKind is JsonValueKind.True;
    }

    // One nested `<name>.version` string: null when any link is
    // missing or null — a release that does not carry the runtime has
    // none to compare against — and a problem when a link that is
    // present is not the kind it must be, or the `version` member is
    // present with another kind or as a string `VersionPattern`
    // refuses, faulting `<name>.version`, the full label (reviews
    // 1.3-r1, item 2; 1.3-r4, item R4-3; ruling R3-1).
    private static string? VersionAt(JsonElement element, string name, MemberFaults faults)
    {
        if (!TryMember(element, name, static kind => kind is JsonValueKind.Object, faults, out JsonElement runtime))
        {
            return null;
        }

        return CheckVersionShape(runtime, "version", $"{name}.version", faults);
    }

    // One version member, read once, in the one place every version
    // the rules parse goes through (reviews 1.3-r4, items R4-2,
    // R4-3; 1.3-r5, item R5-1): the member read is the answer when
    // it is a string `VersionPattern` accepts; a member missing or
    // JSON null is absent — null, no fault — and one present with
    // another kind, or a present string the pattern refuses — the
    // empty string among them — is itself one problem under `label`,
    // the member's full name as the other problems name it
    // (`release-version`, `runtime.version`, `sdk.version`,
    // `sdks.version`), and null too, for the rules skip a version
    // they cannot parse and the stated release or component would
    // silently vanish (ruling R3-1).
    private static string? CheckVersionShape(JsonElement element, string name, string label, MemberFaults faults)
    {
        if (element.ValueKind is not JsonValueKind.Object
            || !element.TryGetProperty(name, out JsonElement member)
            || member.ValueKind is JsonValueKind.Null)
        {
            return null;
        }

        if (member.ValueKind is JsonValueKind.String
            && member.GetString() is { } text
            && VersionPattern.IsMatch(text))
        {
            return text;
        }

        faults.Unreadable(label);
        return null;
    }

    // One string member of a channel file: the empty string when the
    // member is missing or null, and a problem when it is present with
    // another kind (review 1.3-r1, item 2).
    private static string StringAt(JsonElement element, string name, MemberFaults faults)
    {
        if (!TryMember(element, name, static kind => kind is JsonValueKind.String, faults, out JsonElement member))
        {
            return string.Empty;
        }

        return member.GetString() ?? string.Empty;
    }
}
