using System.Globalization;

namespace Sy11a.Gate.GitProcess;

// The rules one tree listing is held to before anything walks it (case
// 0011 R-062): the byte cap of the whole listing, the character cap of
// one path and the depth cap of one path.
//
// The byte cap bounds what git answers; the two path caps bound what
// the answers make of the walks above them. Every walk of a listing
// that takes the prefixes of a path - the directories the tracked paths
// make, the ancestors of a project - allocates every prefix of every
// path, so a listing of long deep paths turns megabytes of listing into
// gigabytes of prefixes.
//
// The rules are one rule, shared: the settings view of the gate
// (`HeadTreeSettingsRepository`) and the head read of the deps command
// (`HeadCommit`) hold a listing to them alike, so one hostile path is
// refused the same way wherever it is read.
public static class TreeListingRules
{
    // The byte cap of the whole tree listing: a monorepo's tree lists
    // in a few MiB (`-z`, one line per path with mode, type, oid and
    // size), and 64 MiB is far past any honest repository while it
    // still bounds a hostile one - a listing that grows past it fails
    // closed as the problem of the settings.
    public const long ListingCapBytes = 64L * 1024 * 1024;

    // The character cap of one tree path (review 1.4, item 5): the
    // byte cap bounds the whole listing, but a few paths of a few
    // kilobytes each fit it while every prefix walk downstream
    // allocates each prefix of every path, and one such path asks for
    // gigabytes. 4096 characters is far beyond any honest checkout
    // (Windows MAX_PATH is 260), and git puts no limit on a name.
    public const int MaxPathLength = 4096;

    // The depth cap of one tree path, in segments (review 1.4, item
    // 5): git allows a tree up to `core.maxTreeDepth` (4096) deep,
    // and a path one segment deeper costs one more prefix in every
    // prefix walk, so the depth is capped on its own. 128 segments is
    // far beyond any honest checkout, and with the length cap it
    // bounds every prefix walk at O(MaxPathLength) per path.
    public const int MaxPathDepth = 128;

    // The first path past either cap, or null: one pass over the
    // listing, no walk of it, naming the length or the depth that
    // broke and the path through the one sanitiser every message of
    // the gate shares (m7) - the repository chooses the bytes, so the
    // path is cut and cleaned before it reaches a message. The subject
    // names the listing the message is about ("the head tree", "the
    // commit's tree"), so the one rule reads right wherever it is
    // applied.
    public static string? HostilePathOf(IReadOnlyList<GitTreeEntry> entries, string subject)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);

        foreach (GitTreeEntry entry in entries)
        {
            if (entry.Path.Length > MaxPathLength)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{subject} lists a path of {entry.Path.Length} characters, past the cap of {MaxPathLength}: '{BoundedGit.Sanitized(entry.Path)}'");
            }

            int depth = DepthOf(entry.Path);
            if (depth > MaxPathDepth)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{subject} lists a path {depth} segments deep, past the cap of {MaxPathDepth}: '{BoundedGit.Sanitized(entry.Path)}'");
            }
        }

        return null;
    }

    // The depth of one tree path in segments: the separators plus
    // one, the same count the prefix walks step through.
    private static int DepthOf(string path)
    {
        int depth = 1;
        foreach (char c in path)
        {
            if (c is '/')
            {
                depth++;
            }
        }

        return depth;
    }
}
