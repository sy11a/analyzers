using System.Diagnostics.CodeAnalysis;

namespace Sy11a.Docs.Repository;

// The resolver of the symlinks of a repository (case 0009 R-030, R-040).
//
// A symlink of the git index holds the path of its target as text (S-1),
// and the harness reads the file the link points at in the place of the
// link: a chain of links is followed to the regular file at its end, and
// the chain is no hop of the `@` closure.
//
// A link to a directory is followed too: the path below the link is the
// path below the target of the link, and the regular file at its end is
// the file the path names.
//
// The resolution fails when a link points outside the repository, when the
// target of a link is no tracked file of the repository (an untracked
// path or a gitlink) and when the links form a loop.
internal static class SymlinkResolver
{
    // The number of links a chain may hold: a chain of more links is a
    // loop, and no file is at the end of it.
    //
    // The bound is the one of the resolver: LinkedPaths and the walk of
    // the instructions entries read the same bound, so the three cannot
    // drift apart (#901).
    internal const int MaxLinks = 8;

    // The regular file the path names: the path itself for a regular
    // file, and the file the links of the path point at for a symlink.
    //
    // The failure is None when the path resolves, and the path is null
    // when it does not: the resolver names the reason, and the rule that
    // reads the resolution writes the message of it.
    //
    // The target texts of the links are the ones the snapshot read
    // before (#781, #901): every link of the chain is looked up in the
    // texts, and no link of the chain is read by a process of its own.
    // A link the one read dropped (a blob above the bound of a target)
    // is no key of the texts, and the chain names no file: the same
    // answer the single read gives. The texts are null when the caller
    // holds none: every link of the chain is read by a process of its
    // own then.
    public static async Task<ResolvedFile> ResolveAsync(
        RepositorySnapshot snapshot,
        string path,
        IReadOnlyDictionary<string, string>? linkTexts,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(path);

        // The chain of links: the path that is looked at now is the path
        // itself, and the target of the first link is the path itself.
        Chain chain = new(Current: path, Start: path, Target: path, Links: 0);

        while (true)
        {
            // The link that is followed, and the path below it: the path
            // itself for a link to a file, and the path below the link
            // for a link to a directory.
            string link;
            string below;
            IndexEntry linkEntry;

            if (snapshot.TryGetEntry(chain.Current, out IndexEntry? entry))
            {
                if (entry.IsRegular)
                {
                    return new ResolvedFile(Path: chain.Current, Failure: SymlinkFailure.None, Target: string.Empty);
                }

                if (!entry.IsSymlink)
                {
                    // A gitlink is a directory of another repository: it is no
                    // file of this one.
                    return NotTracked(chain.Target);
                }

                link = chain.Current;
                linkEntry = entry;
                below = string.Empty;
            }
            else
            {
                // The index holds no file at the path: the path may lie
                // below a link to a directory, and the file it names is
                // the file below the target of the link.
                if (!LinkedDirectory(snapshot, chain.Current, out string? directory, out IndexEntry? linkedEntry))
                {
                    // The target is no file of this repository.
                    return NotTracked(chain.Target);
                }

                link = directory;
                linkEntry = linkedEntry;
                below = chain.Current[directory.Length..];
            }

            (ResolvedFile? failure, Chain next) = await FollowAsync(snapshot, link, linkEntry, below, chain, linkTexts, ct).ConfigureAwait(false);
            if (failure is not null)
            {
                return failure;
            }

            chain = next;
        }
    }

    // The link to a directory the path lies below: the shortest prefix
    // of the path at a '/' boundary that the index holds as a link, or
    // null when the path lies below no link.
    //
    // The prefix is never the path itself: a link at the path is a link
    // to a file, and the resolver follows it as one.
    public static string? LinkedDirectory(RepositorySnapshot snapshot, string path)
    {
        return LinkedDirectory(snapshot, path, out string? directory, out _)
            ? directory
            : null;
    }

    private static bool LinkedDirectory(
        RepositorySnapshot snapshot,
        string path,
        [NotNullWhen(true)] out string? directory,
        [NotNullWhen(true)] out IndexEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(path);

        directory = null;
        entry = null;

        // The shortest prefix of the path at a '/' boundary that the index
        // holds as a link: the answer is the path of the entry itself, the
        // string the snapshot holds (#781).
        if (!snapshot.TryGetPrefixEntry(path, static found => found.IsSymlink, out IndexEntry? link, out _))
        {
            return false;
        }

        directory = link.Path;
        entry = link;
        return true;
    }

    // The link that is followed: the link is one link of the chain, and
    // the path below the target of the link is the path the resolver
    // looks at next.
    //
    // The failure is null when the chain goes on, and the chain is then
    // the one that follows the link.
    private static async Task<(ResolvedFile? Failure, Chain Next)> FollowAsync(
        RepositorySnapshot snapshot,
        string link,
        IndexEntry entry,
        string below,
        Chain chain,
        IReadOnlyDictionary<string, string>? linkTexts,
        CancellationToken ct)
    {
        int links = chain.Links + 1;
        if (links > MaxLinks)
        {
            // The links point at each other: the chain has no end.
            return (new ResolvedFile(Path: null, Failure: SymlinkFailure.Loop, Target: chain.Start), chain);
        }

        // The blob of a link holds the path of its target: on a clone
        // with core.symlinks=false the file on disk holds the target as
        // text (S-1). The read is the capped one the listing shares
        // (#781): a blob above RepositorySnapshot.MaxLinkTargetBytes is
        // dropped, and a link that holds one is dangling here as it is
        // there — the readers and the listing agree on what a link
        // with a target too long to follow is. A resolver that follows
        // the texts of the one read (linkTexts, #901) takes a missing
        // key as the dropped blob, the dangling answer of the capped
        // read.
        string? blob;
        if (linkTexts is null)
        {
            blob = await snapshot.ReadLinkTargetAsync(entry, ct).ConfigureAwait(false);
        }
        else if (!linkTexts.TryGetValue(link, out string? known))
        {
            blob = null;
        }
        else
        {
            blob = known;
        }
        if (blob is null)
        {
            // The blob of the link is above the bound of a target: no
            // system follows a path that long, and the link is
            // dangling. A failure of its own, for the resolver read no
            // target it could name in a message.
            return (new ResolvedFile(Path: null, Failure: SymlinkFailure.TargetTooLong, Target: string.Empty), chain);
        }

        (string? resolved, string text) = Target(link, blob);
        if (text.Length is 0)
        {
            // An empty target names no file at all: the link is
            // dangling, not a link to the directory of the link itself.
            return (NotTracked(text), chain);
        }

        if (resolved is null)
        {
            // The target leaves the repository.
            return (new ResolvedFile(Path: null, Failure: SymlinkFailure.LeavesRepository, Target: text), chain);
        }

        // The path below the link is the path below the target of the link.
        return (null, new Chain(Join(resolved, below), chain.Start, text + below, links));
    }

    // The path below the target of the link: the target at the root of the
    // repository is no name, and the path below it has no '/' of its own.
    // LinkedPaths joins the hops of its target resolutions through this
    // helper too (#781), so the walk and the resolver agree on where a
    // path below a target at the root lies.
    internal static string Join(string resolved, string below)
        => resolved.Length is 0 ? below.TrimStart('/') : resolved + below;

    // The target of a link, the one way the gate reads it: the text of
    // the blob the link holds, trimmed of the end of the line git
    // writes, and the path it names, resolved against the directory of
    // the link. LinkedPaths reads the targets of its listing through
    // this helper too (#781), so the walk and the resolver cannot drift
    // apart in how a target is read and resolved.
    internal static (string? Resolved, string Text) Target(string linkPath, string blob)
    {
        string text = blob.TrimEnd('\r', '\n');

        return (RepositoryPaths.Resolve(RepositoryPaths.DirectoryOf(linkPath), text), text);
    }

    // The failure of a target that is no tracked file of the repository.
    private static ResolvedFile NotTracked(string target)
        => new(Path: null, Failure: SymlinkFailure.NotTracked, Target: target);

    // The chain of links that is followed: the path that is looked at
    // now, the path the chain began at, the text of the target of the
    // last link (the path itself before the first link is followed), and
    // the number of links that were followed.
    private sealed record Chain(string Current, string Start, string Target, int Links);
}
