using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sy11a.Deps.Mirror;

// The sources the platform half of the mirror downloads (case 0011 slice
// 1.2): the .NET release index, each channel's releases.json as that index
// lists it, and the CISA KEV feed. The URLs are fixed in the code, never
// read from settings (plan ruling "Downloads"): a repository cannot decide
// which advisories the gate reads. Partial because the GeneratedRegex
// source generator needs the partial declaration.
internal static partial class MirrorSources
{
    // The index every `mirror update` starts from: it names the channels
    // and where each channel's releases.json lives.
    public static MirrorSource ReleaseIndex { get; } = new(
        "dotnet-releases-index",
        new Uri("https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json"),
        "dotnet-releases-index.json",
        "releases-index");

    // The CISA KEV feed: the one source that pins a deadline to zero days
    // (R-030).
    public static MirrorSource Kev { get; } = new(
        "cisa-kev",
        new Uri("https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json"),
        "cisa-kev.json",
        "vulnerabilities");

    // The size cap of one download (plan ruling "Downloads"): the mirror
    // streams to disk, and a source that sends more than this is refused,
    // not stored.
    public const long MaxBytes = 64L * 1024 * 1024;

    // The depth cap of every JSON parse of the mirror: the feeds are
    // downloaded data, and a document nested deeper than anything they ship
    // is an attack, not an advisory.
    public const int MaxJsonDepth = 64;

    // The channel version becomes part of a file name, so it is one to
    // three digits, a dot, one to three digits and nothing else — no
    // traversal, no newline ($ also matches before one, so \z anchors the
    // end for real).
    [GeneratedRegex("^[0-9]{1,3}\\.[0-9]{1,3}\\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ChannelVersionPattern { get; }

    // One channel's releases.json, as the release index lists it. Null
    // unless the channel version is safe as a file name and the URL is an
    // absolute https URL on the one host the plan allows, on the default
    // port, with no user info: the index is downloaded data, and a redirect
    // planted in it goes nowhere. A refused entry is a non-source, not an
    // exception for the caller to catch.
    public static MirrorSource? Channel(string channelVersion, string releasesJsonUrl)
    {
        if (channelVersion is null || !ChannelVersionPattern.IsMatch(channelVersion))
        {
            return null;
        }

        if (releasesJsonUrl is null
            || !Uri.TryCreate(releasesJsonUrl, UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, "https", StringComparison.Ordinal)
            || uri.Port is not 443
            || uri.UserInfo.Length is not 0
            || !string.Equals(uri.Host, "builds.dotnet.microsoft.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new MirrorSource(
            $"dotnet-releases-{channelVersion}",
            uri,
            $"dotnet-releases-{channelVersion}.json",
            "releases");
    }

    // The channels a release index lists, in the index's order, or null
    // when the document is not a release index at all: no
    // `releases-index` member, one that is not an array, or an empty one
    // (review 1.2-r1, item 2) — a mirror judged complete on such an
    // index would hold no channel data, so the callers report the index
    // unreadable. An entry whose member is missing or not a string is
    // read as the empty string, not skipped here: `Channel` refuses it,
    // so the one rule about what an index may name lives in one place.
    public static IReadOnlyList<(string Channel, string Url)>? ListedChannels(JsonDocument index)
    {
        ArgumentNullException.ThrowIfNull(index);

        if (MirrorSource.ShapeFailure(ReleaseIndex, index.RootElement) is not null)
        {
            return null;
        }

        List<(string Channel, string Url)> channels = [];
        foreach (JsonElement entry in index.RootElement.GetProperty("releases-index").EnumerateArray())
        {
            channels.Add((StringAt(entry, "channel-version"), StringAt(entry, "releases.json")));
        }

        return channels;
    }

    // One string member of an index entry, or the empty string when the
    // member is missing or not a string.
    private static string StringAt(JsonElement entry, string name)
    {
        if (entry.ValueKind is not JsonValueKind.Object
            || !entry.TryGetProperty(name, out JsonElement member)
            || member.ValueKind is not JsonValueKind.String)
        {
            return string.Empty;
        }

        return member.GetString() ?? string.Empty;
    }
}
