using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Sy11a.Docs.Repository;

// The tracked files the harness sees below the directory symlinks of a
// repository (#781): every file is listed under the name the harness
// sees (the linked path), with the index path of the file it is (the
// real path).
//
// With `.claude -> shared/claude` tracked as a symlink, the index holds
// the link `.claude` and the regular files `shared/claude/...`, but no
// entry named `.claude/CLAUDE.md` or `.claude/rules/x.md`: the harness
// loads those names, and this listing hands each of them to the reader
// that resolves it.
//
// A link to a file and a dangling link add nothing (their own findings
// stay with the rules that judge a link, SYD0001 and SYD0005), a gitlink
// is no file of this repository, and a linked path the index holds as an
// entry of its own is not listed: the index wins. That conflict of a
// directory and a file is one git refuses to write, so a repository
// reaches it only through a hand-made index, and the listing keeps the
// branch as a defense.
internal sealed class LinkedPaths
{
    // The number of directory links a chain may expand: a chain that
    // nests more of them is a loop, and no file is below the end of it.
    // SymlinkResolver counts every link of a path, a final link to a
    // file among them: a listed path at the depth of this bound whose
    // entry is a link to a file resolves as a loop there, and it adds
    // nothing, with no finding of its own. The bound is the one of the
    // resolver (SymlinkResolver.MaxLinks), so the listing and the
    // resolver cannot drift apart (#901).

    // The bounds of the listing (#781): a repository is untrusted
    // input, and its directory links may fan out (k links wide and 8
    // deep list k^8 linked paths) while every nested expansion makes
    // the linked name longer by the path inside the target, so neither
    // the paths the walk spells nor the characters of them have a bound
    // of their own. The walk stops at both: it spells no more than
    // MaxLinkedPaths linked paths and no more than MaxLinkedCharacters
    // characters of them, stored or not. The two bounds cover the
    // spelling of the listing alone: the reads of the link blobs are
    // bounded apart, by the byte bounds of RepositorySnapshot, and the
    // resolution of a target is bounded by the chain limit. The
    // listing is never cut: a repository over a bound stops the run as
    // the SY-LINKS tool problem instead.
    internal const int MaxLinkedPaths = 100_000;

    // The character bound of the listing (#781): 32 Mi of spelled
    // characters, the sum of the lengths of every linked path the walk
    // spells, stored or not, counted the same way and at the same place
    // as the paths of MaxLinkedPaths.
    internal const int MaxLinkedCharacters = 33_554_432;

    private readonly SortedDictionary<string, string> _real;

    private LinkedPaths(SortedDictionary<string, string> real)
    {
        _real = real;
        Files = [.. real.Keys];
    }

    // The empty listing: no tracked directory link, no linked path.
    public static LinkedPaths Empty { get; } = new([with(StringComparer.Ordinal)]);

    // The linked paths, sorted ordinal.
    public IReadOnlyList<string> Files { get; }

    // The listing of the snapshot: every tracked symlink of the index
    // whose target is a tracked directory — through the links the
    // target stands on, when it reaches that directory only through
    // them — is expanded below its name, and a link below such a
    // directory that points at a tracked directory of its own is
    // expanded the same way, under its linked name.
    public static async Task<LinkedPaths> BuildAsync(RepositorySnapshot snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Dictionary<string, ResolvedTarget?> targets = await TargetsAsync(snapshot, ct).ConfigureAwait(false);

        return new LinkedPaths(new Walk(snapshot, targets).Run());
    }

    // The tracked directory every symlink of the index points at,
    // resolved once before the walk: the walk looks the targets up and
    // reads no link blob twice, however far the links fan out (#781).
    //
    // The target texts come from the one read of the snapshot
    // (RepositorySnapshot.ReadAllLinkTargetsAsync): one `git cat-file
    // --batch` process reads every distinct link blob — links that share
    // a blob share one read and one text — where a read per link would
    // start one process per link, no blob above
    // RepositorySnapshot.MaxLinkTargetBytes is held, and the bytes of the
    // distinct blobs that are held are bounded by
    // RepositorySnapshot.MaxLinkTargetTotalBytes, counted while they are
    // read (#781). The walk of the instructions entries shares this one
    // read, so the byte budget is one for the run and not one per reader
    // (#901).
    private static async Task<Dictionary<string, ResolvedTarget?>> TargetsAsync(RepositorySnapshot snapshot, CancellationToken ct)
    {
        List<IndexEntry> links = [];
        foreach (IndexEntry entry in snapshot.Entries)
        {
            if (entry.IsSymlink)
            {
                links.Add(entry);
            }
        }

        IReadOnlyDictionary<string, string> blobs = await snapshot.ReadAllLinkTargetsAsync(ct).ConfigureAwait(false);

        Dictionary<string, ResolvedTarget?> targets = [with(StringComparer.Ordinal)];
        foreach (IndexEntry link in links)
        {
            targets[link.Path] = blobs.TryGetValue(link.Path, out string? text)
                ? TargetDirectory(snapshot, link.Path, text, blobs)
                : null;
        }

        return targets;
    }

    private sealed class Walk
    {
        private readonly RepositorySnapshot _snapshot;
        private readonly Dictionary<string, ResolvedTarget?> _targets;

        public readonly SortedDictionary<string, string> Linked = [with(StringComparer.Ordinal)];

        // The entries below a real directory, listed once per directory:
        // every expansion of the same directory reuses the listing, and
        // only the linked names the entries are spelled under multiply.
        // The listing holds only symlink and regular entries: a gitlink
        // is no file and adds nothing.
        private readonly Dictionary<string, IReadOnlyList<IndexEntry>> _listings = [with(StringComparer.Ordinal)];

        // The work list of the expansions: the directory the harness
        // sees (the linked directory), the directory of the index it is
        // (the real directory), with the real directories the chain
        // above it already expanded and the number of links that chain
        // has used so far — one per expansion, and one per hop that
        // resolved the target of one.
        private readonly Queue<Expansion> _work = new();

        // Every path the walk spells below a link, stored or not, with
        // the characters of those paths: a linked path the index holds
        // as an entry and a path spelled twice are work of the walk
        // too, so the bounds hold them as well (#781).
        private int _spelled;
        private long _spelledCharacters;

        public Walk(RepositorySnapshot snapshot, Dictionary<string, ResolvedTarget?> targets)
        {
            _snapshot = snapshot;
            _targets = targets;
            EnqueueLinks();
        }

        private void EnqueueLinks()
        {
            foreach (IndexEntry entry in _snapshot.Entries)
            {
                if (!entry.IsSymlink)
                {
                    continue;
                }

                ResolvedTarget? target = _targets[entry.Path];
                if (target is null)
                {
                    continue;
                }

                _work.Enqueue(new Expansion(entry.Path, target.Directory, [with(global::System.StringComparer.Ordinal)], target.Links));
            }
        }

        public SortedDictionary<string, string> Run()
        {
            while (_work.Count > 0)
            {
                Expansion expansion = _work.Dequeue();

                if (expansion.Expanded.Contains(expansion.Directory))
                {
                    // The chain points at a directory it already expanded: a
                    // cycle adds nothing more.
                    continue;
                }

                HashSet<string> expanded = new(expansion.Expanded, StringComparer.Ordinal) { expansion.Directory };

                Expand(expansion, expanded);
            }

            return Linked;
        }

        private void Expand(Expansion expansion, HashSet<string> expanded)
        {
            if (!_listings.TryGetValue(expansion.Directory, out IReadOnlyList<IndexEntry>? listing))
            {
                listing = Listing(expansion.Directory);
                _listings[expansion.Directory] = listing;
            }

            foreach (IndexEntry entry in listing)
            {
                string? below = Below(expansion.Directory, entry.Path);
                if (below is null)
                {
                    continue;
                }

                string linkedPath = expansion.Linked + below;
                Count(linkedPath.Length);

                if (_snapshot.IsTracked(linkedPath))
                {
                    // The index holds a file of its own at the linked
                    // path: the index wins. That conflict of a directory
                    // and a file is one git refuses to write, so a
                    // repository reaches it only through a hand-made
                    // index, and the branch stays as a defense.
                    continue;
                }

                if (entry.IsSymlink)
                {
                    // A link below the target is listed under its linked
                    // name: the readers resolve it.
                    Linked[linkedPath] = entry.Path;

                    ResolvedTarget? target = _targets[entry.Path];
                    if (target is not null && expansion.Depth + target.Links <= SymlinkResolver.MaxLinks)
                    {
                        _work.Enqueue(new Expansion(linkedPath, target.Directory, expanded, expansion.Depth + target.Links));
                    }
                }
                else if (entry.IsRegular)
                {
                    Linked[linkedPath] = entry.Path;
                }
            }
        }

        // One more spelled path and its characters, counted into the
        // bounds of the listing (#781): past either bound the walk
        // stops with the SY-LINKS tool problem, for the listing is
        // never cut.
        private void Count(int characters)
        {
            _spelled++;
            _spelledCharacters += characters;
            if (_spelled <= MaxLinkedPaths && _spelledCharacters <= MaxLinkedCharacters)
            {
                return;
            }

            throw new LinkedPathsLimitException(
                "the directory links of the repository list more than "
                + MaxLinkedPaths.ToString("N0", CultureInfo.InvariantCulture)
                + " paths or more than "
                + MaxLinkedCharacters.ToString("N0", CultureInfo.InvariantCulture)
                + " characters; the gate does not truncate the listing (#781)");
        }

        // The entries of the index below the directory, as a range of
        // the sorted index instead of a scan of it: the index is sorted
        // by path, so the entries below `directory + "/"` are one
        // contiguous range of it, and a listing costs its own size, not
        // the size of the whole index per directory (#781). The root of
        // the repository (a directory with no name of its own) has no
        // prefix of its own: its range is every entry.
        //
        // Only symlink and regular entries are held: a gitlink is no
        // file and adds nothing, but the range scans it all the same,
        // so every gitlink the scan looks at is counted into the bound
        // of the paths — one path, and no characters, for the scan
        // spells no linked path of it (#781).
        private IReadOnlyList<IndexEntry> Listing(string directory)
        {
            IReadOnlyList<IndexEntry> entries = _snapshot.Entries;
            string prefix = directory.Length is 0 ? string.Empty : directory + "/";

            // The first entry whose path is ordinal >= the prefix, by
            // binary search over the sorted paths: the entry the range
            // starts at.
            int low = LowerBound(entries, prefix);

            // The entries of the range, while they stay below the
            // directory: an entry past the first one that is not below
            // it is past the range too, for the index is sorted.
            List<IndexEntry> below = [];
            for (int i = low; i < entries.Count && entries[i].Path.StartsWith(prefix, StringComparison.Ordinal); i++)
            {
                IndexEntry entry = entries[i];
                if (entry.IsSymlink || entry.IsRegular)
                {
                    below.Add(entry);
                }
                else
                {
                    Count(0);
                }
            }

            return below;
        }
    }

    // The first entry of the sorted index whose path is ordinal >= the
    // prefix, by binary search over the sorted paths: the entry the
    // range of the prefix starts at, and the entry the range of a
    // directory of the index starts at.
    //
    // The walk of the instructions of the repository asks the same
    // question of the index, for the children of a directory are the
    // first entries of the range of the directory (#901).
    internal static int LowerBound(IReadOnlyList<IndexEntry> entries, string prefix)
    {
        int low = 0;
        int high = entries.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (string.CompareOrdinal(entries[middle].Path, prefix) < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    // The index path of the file the linked path names, or false when
    // the listing holds no linked path of that name.
    public bool TryGetReal(string linkedPath, [NotNullWhen(true)] out string? realPath)
    {
        ArgumentNullException.ThrowIfNull(linkedPath);

        return _real.TryGetValue(linkedPath, out realPath);
    }

    // The path of the entry below the directory, with the '/' that
    // separates the two, or null when the entry is not below the
    // directory. The root of the repository (a directory with no name of
    // its own) holds every entry of the index.
    private static string? Below(string directory, string path)
    {
        if (directory.Length is 0)
        {
            return "/" + path;
        }

        return path.StartsWith(directory + "/", StringComparison.Ordinal)
            ? path[directory.Length..]
            : null;
    }

    // The tracked directory the link points at, from the target text
    // read before: the text is trimmed and resolved against the
    // directory of the link, the way SymlinkResolver reads the target
    // of a link, and the path it names is followed through the links it
    // is or stands on — a target that is a link of its own (`a -> b`
    // with `b -> shared`) or that lies below one (`a -> v/x` with `v` a
    // link) names the directory at the end of that chain. Every hop of
    // the chain is one link of the chain limit, and the answer holds
    // the links the resolution used.
    //
    // Null when the target is empty, leaves the repository, names no
    // tracked directory of it or passes the chain limit: a link to a
    // file and a dangling link add nothing.
    //
    // The directory of the answer is the string the snapshot itself
    // stores for the tracked directory, not the resolved copy of it
    // (#781): one instance in all, whatever the number of the links
    // that point at the directory is, so the targets built before any
    // bound of the walk applies hold no copy of a directory per link.
    //
    // The walk of the instructions entries resolves the directory a link
    // points at through this same helper (#901), so the two cannot drift
    // apart.
    internal static ResolvedTarget? TargetDirectory(
        RepositorySnapshot snapshot,
        string linkPath,
        string text,
        IReadOnlyDictionary<string, string> linkTexts)
    {
        (string? start, string target) = SymlinkResolver.Target(linkPath, text);
        if (target.Length is 0 || start is null)
        {
            // An empty target is a link to no directory, and a target
            // that leaves the repository names none of it either.
            return null;
        }

        string resolved = start;
        int links = 1;
        string? tracked;
        while (!snapshot.TryGetTrackedDirectory(resolved, out tracked))
        {
            string? link = LinkOnPath(snapshot, resolved, out string below);
            if (link is null || links >= SymlinkResolver.MaxLinks || !linkTexts.TryGetValue(link, out string? blob))
            {
                return null;
            }

            (string? next, string hop) = SymlinkResolver.Target(link, blob);
            if (hop.Length is 0 || next is null)
            {
                return null;
            }

            resolved = SymlinkResolver.Join(next, below);
            links++;
        }

        return new ResolvedTarget(tracked, links);
    }

    // The link the path is or stands on: the path itself when the index
    // holds it as a symlink, else the shortest prefix of it at a '/'
    // boundary that the index holds as a symlink, with the part of the
    // path below the link (nothing for the path itself). Null when no
    // part of the path is a link: the path names no directory a link
    // could lead to.
    //
    // The prefixes are walked by the snapshot, one end that grows from
    // slash to slash, and the walk stops at the first prefix that is
    // neither a link nor a tracked directory: the parent of a link is
    // always a tracked directory, so past that prefix no longer one is a
    // link either, and the walk stops early; each lookup still hashes
    // its whole prefix. No prefix of the path is copied for its lookup,
    // and the answer — the link and the part below it — is the path of
    // the entry itself, the string the snapshot holds (#781). The path
    // may be as long as the directory of the link and a target of four
    // kilobytes, so a copy of every prefix would copy the path once per
    // '/' of it.
    private static string? LinkOnPath(RepositorySnapshot snapshot, string path, out string below)
    {
        if (snapshot.TryGetEntry(path, out IndexEntry? self) && self.IsSymlink)
        {
            below = string.Empty;
            return self.Path;
        }

        if (snapshot.TryGetPrefixEntry(path, static found => found.IsSymlink, out IndexEntry? link, out int prefixLength))
        {
            below = path[prefixLength..];
            return link.Path;
        }

        below = string.Empty;
        return null;
    }

    // One expansion of the work list: the directory the harness sees
    // (the linked directory), the directory of the index it is (the real
    // directory), the real directories the chain above it already
    // expanded, and the number of links that chain has used so far —
    // one per expansion, and one per hop that resolved the target of
    // one.
    private sealed record Expansion(string Linked, string Directory, HashSet<string> Expanded, int Depth);

    // The tracked directory a link points at, and the links that
    // resolution used: the link itself and every hop of the chain its
    // target needed, for the depth of the expansion of the chain limit.
    //
    // The answer crosses to the rules, so it is internal and not private
    // (#901).
    internal sealed record ResolvedTarget(string Directory, int Links);
}
