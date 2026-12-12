using System.Text.RegularExpressions;
using Sy11a.Docs.Markdown;
using Sy11a.Docs.Repository;
using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// SYD0006, the Markdown links of the AI items (case 0009 R-031, R-032).
//
// A link of an AI item names a file of the repository or a directory of
// it, and a fragment of the link names a heading of the file it names. A
// link that names nothing is a finding: the agent follows the link and
// finds no file, or no heading.
//
// A link of the network and a link of another repository name no file of
// this repository, and the gate checks neither. A link that names a path
// of the machine and a link that uses a '\' as a separator are findings:
// the first names a file of the machine, and the second names no file at
// all on the system the reader reads it on.
//
// A link that names a file below a submodule of the repository names a
// file of another repository: the gate cannot see it, and the link
// resolves. A link that reaches a submodule through a symlink of the
// repository names a file of another repository too, and resolves as the
// direct path below the gitlink does (#940).
//
// Every source is read once by its resolved path, and the findings of its
// links sit on that path: the same file is one file, however many paths
// name it.
internal static class LinkRule
{
    // The rule of the Markdown links.
    private const string RuleId = "SYD0006";

    // The check of the links of every source of the run: the findings of
    // the links that name no file of the repository and the findings of
    // the links whose fragment names no heading of the file they name.
    public static async Task<IReadOnlyList<Finding>> CheckAsync(
        RepositorySnapshot snapshot,
        ImportClosures closures,
        IReadOnlyDictionary<string, AiCollection> inventory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(closures);
        ArgumentNullException.ThrowIfNull(inventory);

        IReadOnlyList<string> sources = await LinkSources
            .CollectAsync(closures, inventory, ct)
            .ConfigureAwait(false);

        Checker checker = new(snapshot, ct);

        foreach (string source in sources)
        {
            await checker.SourceAsync(source).ConfigureAwait(false);
        }

        return checker.Findings();
    }

    // The facts of a file: the frontmatter is split off and the body is
    // parsed. A pattern of the file that cannot be matched is a pattern
    // problem of the repository, and the run stops with it.
    private static MarkdownFacts Read(string text, string path)
    {
        try
        {
            return MarkdownReader.Read(FrontmatterSplitter.Split(text));
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw PatternFailure(path, ex);
        }
    }

    // The target of a link: the pattern of the link is read outside the
    // reader of the file, and a pattern that cannot be matched is a
    // pattern problem of the repository, and the run stops with it.
    private static LinkTarget Parse(string url, string text, string path)
    {
        try
        {
            return LinkTarget.Parse(url, text);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw PatternFailure(path, ex);
        }
    }

    // The failure of a pattern of a file: the file could not be read, and
    // the run stops with it.
    //
    // The file is named as it is resolved, and the message of the
    // exception may hold the text of the repository (a regex error names
    // the pattern), so it is cleaned before it is shown.
    private static PatternException PatternFailure(string path, Exception ex)
    {
        return new PatternException(
            "the links of '" + Sy11a.Gate.ShownText.Of(path) + "' could not be read: " + Sy11a.Gate.ShownText.Clean(ex.Message),
            ex);
    }

    // True when the path names a Markdown file: a fragment is checked
    // only for a Markdown file, for no other file has a heading.
    private static bool IsMarkdown(string path)
    {
        return path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase);
    }

    // The fragment as the anchors of a file hold it: the fragment is
    // lower-cased first, and the prefix of the anchors of the content of
    // a user is dropped behind it.
    private static string Normalize(string fragment)
    {
        const string Prefix = "user-content-";

        string text = fragment.ToLowerInvariant();

        return text.StartsWith(Prefix, StringComparison.Ordinal)
            ? text[Prefix.Length..]
            : text;
    }

    // The message of a target that resolves to no file of the repository:
    // the reason it does not resolve, or the plain fact that it does not
    // resolve.
    private static string FailureMessage(ResolvedFile file)
    {
        return file.Failure is SymlinkFailure.NotTracked
            ? "does not resolve to a tracked file or directory"
            : SymlinkMessage.Of(file);
    }

    // The check of one run: the findings it holds, the files it has read
    // already and the anchors of the files it has read.
    private sealed class Checker
    {
        // The number of links the chain of the links of a path may hold:
        // the resolver follows eight of them, and a chain of more links
        // is a loop, and no file is at the end of it.
        private const int MaxLinks = 8;

        private readonly RepositorySnapshot _snapshot;
        private readonly CancellationToken _ct;

        // The findings of the run.
        private readonly List<Finding> _findings = [];

        // The resolved paths of the files that were read already: a file
        // is read once, however many paths name it.
        private readonly HashSet<string> _read = [with(StringComparer.Ordinal)];

        // The anchors of the files that were read already, by the
        // resolved path of the file.
        private readonly Dictionary<string, IReadOnlySet<string>> _anchors = [with(StringComparer.Ordinal)];

        // The existence of the paths the links name: the file a path
        // names, or null when the path lies below a submodule of the
        // repository. A path is examined once, however many links name
        // it, for the resolution of a path reads the blobs of the
        // repository.
        private readonly Dictionary<string, Existence> _existence = [with(StringComparer.Ordinal)];

        public Checker(RepositorySnapshot snapshot, CancellationToken ct)
        {
            _snapshot = snapshot;
            _ct = ct;
        }

        // The findings of the run, in the order they were found: every
        // link yields one finding at most, and a file is read once, so no
        // two findings share a place.
        public IReadOnlyList<Finding> Findings()
            => [.. _findings];

        // One source of the run: the file is read by its resolved path and
        // its links are checked. A file that was read already is not read
        // again, and the findings of its links sit on the resolved path.
        public async Task SourceAsync(string source)
        {
            (string? resolved, string? text) = await ResolvedFiles
                .ReadTextAsync(_snapshot, source, _ct)
                .ConfigureAwait(false);

            if (resolved is null || text is null)
            {
                // The path holds no file to read: a gitlink, a dangling
                // link or a link that leaves the repository.
                return;
            }

            if (!_read.Add(resolved))
            {
                // The file was read already: the same file is one file.
                return;
            }

            MarkdownFacts facts = Read(text, resolved);
            IReadOnlySet<string> anchors = HeadingAnchors.Of(facts);
            _anchors[resolved] = anchors;

            foreach (MarkdownLink link in facts.Links)
            {
                await LinkAsync(resolved, anchors, link).ConfigureAwait(false);
            }
        }

        // One link of a source: the target of the link names a file of the
        // repository, and a link that names none is a finding.
        private async Task LinkAsync(string source, IReadOnlySet<string> anchors, MarkdownLink link)
        {
            LinkTarget target = Parse(link.Url, link.Text, source);

            switch (target.Kind)
            {
                case LinkTargetKind.NotChecked:
                case LinkTargetKind.CrossRepository:
                    // A link of the network and a link of another
                    // repository name no file of this repository.
                    return;

                case LinkTargetKind.MachinePath:
                    {
                        Add(source, link, "names a path of the machine, not of the repository");
                        return;
                    }

                case LinkTargetKind.Backslash:
                    {
                        Add(source, link, "uses '\\' as a separator; Markdown links take '/'");
                        return;
                    }

                case LinkTargetKind.SameFile:
                    {
                        // The link names the file that holds it, and only
                        // its fragment is checked.
                        await FragmentAsync(source, link, target, source, "this file", anchors).ConfigureAwait(false);
                        return;
                    }

                case LinkTargetKind.Path:
                    {
                        await PathAsync(source, link, target).ConfigureAwait(false);
                        return;
                    }
            }
        }

        // The link names a path of the repository: the path resolves
        // against the root of the repository or against the directory of
        // the file that holds the link, and the file it names must be a
        // tracked file of the repository.
        private async Task PathAsync(string source, MarkdownLink link, LinkTarget target)
        {
            string directory = target.FromRoot ? string.Empty : RepositoryPaths.DirectoryOf(source);
            string? resolved = RepositoryPaths.Resolve(directory, target.Path);

            if (resolved is null)
            {
                // The path climbs above the root of the repository: it
                // names a file of another repository.
                Add(source, link, "leaves the repository; name another repository as <repo>:path");
                return;
            }

            if (IsDirectory(resolved))
            {
                // The path names a directory of the repository, and a
                // directory has no heading to name.
                return;
            }

            Existence existence = await ExistenceAsync(resolved).ConfigureAwait(false);

            if (existence.File is null)
            {
                // The path lies below a submodule of the repository: the
                // files below a gitlink are the files of another
                // repository, and the gate cannot see them. The link
                // resolves, and its fragment is not checked.
                return;
            }

            ResolvedFile file = existence.File;

            string? path = file.Path;
            if (file.Failure is not SymlinkFailure.None || path is null)
            {
                // The reason of the failure follows the URL of the link
                // with a colon, and the plain fact of it with a space.
                Add(
                    source,
                    link,
                    FailureMessage(file),
                    file.Failure is SymlinkFailure.NotTracked ? " " : ": ");
                return;
            }

            await FragmentAsync(source, link, target, path, Sy11a.Gate.ShownText.Of(path), anchors: null).ConfigureAwait(false);
        }

        // The existence of a path of the repository: the file the path
        // names, or the fact that the path lies below a submodule of the
        // repository. The answer is kept, for a path is examined once,
        // however many links name it.
        private async Task<Existence> ExistenceAsync(string path)
        {
            if (_existence.TryGetValue(path, out Existence? known))
            {
                return known;
            }

            Existence existence;

            if (IsBelowSubmodule(path))
            {
                // The files below a gitlink are the files of another
                // repository, and the gate cannot see them: the path
                // resolves, and its fragment is not checked.
                existence = Existence.OfSubmodule();
            }
            else
            {
                ResolvedFile resolved = await SymlinkResolver
                    .ResolveAsync(_snapshot, path, linkTexts: null, _ct)
                    .ConfigureAwait(false);

                // The path names no tracked file of the index: it may still
                // reach a submodule through the links of the path — a
                // gitlink behind a symlink resolves as the direct path
                // below it does (#940) — and the answer is the path the
                // chain of the links ends at: the resolver names the
                // target of the last link as the text the link holds and
                // not as a path of the repository.
                string? end = resolved.Failure is SymlinkFailure.NotTracked
                    ? await EndOfChainAsync(path).ConfigureAwait(false)
                    : null;

                existence = end is not null && (IsSubmodule(end) || IsBelowSubmodule(end))
                    ? Existence.OfSubmodule()
                    : Existence.OfFile(resolved);
            }

            _existence[path] = existence;

            return existence;
        }

        // The path the chain of the links of the path ends at: the path
        // is followed link by link, the way the resolver follows it, and
        // the chain ends at a regular file, at a gitlink or at a path the
        // index holds no file of.
        //
        // The resolver names the target of the last link of the chain as
        // the text the link holds, and that text is no path of the
        // repository: the chain is walked here to know where it ends
        // (#940).
        //
        // Null when the chain ends nowhere: an empty target, a target
        // that leaves the repository, a target too long to be read and a
        // chain of more links than the resolver follows.
        private async Task<string?> EndOfChainAsync(string path)
        {
            string current = path;

            for (int link = 0; link <= MaxLinks; link++)
            {
                if (_snapshot.TryGetEntry(current, out IndexEntry? entry))
                {
                    if (!entry.IsSymlink)
                    {
                        // The chain ends at a regular file or at a gitlink.
                        return current;
                    }

                    string? target = await TargetPathAsync(entry, below: string.Empty).ConfigureAwait(false);
                    if (target is null)
                    {
                        return null;
                    }

                    current = target;
                    continue;
                }

                // The path lies below a link to a directory: the chain
                // goes on at the target of the link, with the part of the
                // path below the link.
                string? directory = SymlinkResolver.LinkedDirectory(_snapshot, current);
                if (directory is null || !_snapshot.TryGetEntry(directory, out IndexEntry? linked))
                {
                    // No link is on the path: the path names no file.
                    return current;
                }

                string? resolved = await TargetPathAsync(linked, current[directory.Length..]).ConfigureAwait(false);
                if (resolved is null)
                {
                    return null;
                }

                current = resolved;
            }

            // The chain holds more links than the resolver follows: it is
            // a loop, and no file is at the end of it.
            return null;
        }

        // The path the link points at: the target of the link, resolved
        // against the directory of the link, with the part of the path
        // below the link appended to it.
        //
        // Null when the link names no target at all, a target that leaves
        // the repository and a target too long to be read: the chain of
        // the links ends nowhere there.
        private async Task<string?> TargetPathAsync(IndexEntry link, string below)
        {
            string? blob = await _snapshot.ReadLinkTargetAsync(link, _ct).ConfigureAwait(false);
            if (blob is null)
            {
                return null;
            }

            (string? resolved, string text) = SymlinkResolver.Target(link.Path, blob);
            if (text.Length is 0 || resolved is null)
            {
                return null;
            }

            return SymlinkResolver.Join(resolved, below);
        }

        // True when the path lies below a submodule of the repository: a
        // gitlink is a directory of another repository, and the files
        // below it are that repository's, not this one's.
        //
        // The prefixes of the path at the '/' boundaries are walked by the
        // snapshot, from the shortest one to the longest, and the walk
        // stops at the first prefix that is neither a tracked directory
        // nor a submodule: the parent of a submodule is always a tracked
        // directory, so past that prefix no longer one is a submodule
        // either.
        private bool IsBelowSubmodule(string path)
            => _snapshot.TryGetPrefixEntry(path, static entry => entry.IsSubmodule, out _, out _);

        // The fragment of a link: it must name a heading of the file the
        // link names.
        //
        // The fragment is checked only for a Markdown file, and never for
        // the plain view of a file: a directory, a file of another kind
        // and the plain view of a file have no heading to name.
        private async Task FragmentAsync(
            string source,
            MarkdownLink link,
            LinkTarget target,
            string path,
            string name,
            IReadOnlySet<string>? anchors)
        {
            if (target.PlainView || target.Fragment is null || target.Fragment.Length is 0)
            {
                return;
            }

            if (!IsMarkdown(path))
            {
                return;
            }

            IReadOnlySet<string> named = anchors ?? await AnchorsAsync(path).ConfigureAwait(false);
            if (named.Contains(Normalize(target.Fragment)))
            {
                return;
            }

            Add(source, link, "names no heading of " + name);
        }

        // The anchors of a file: the slugs of its headings and the values
        // of its `<a>` tags. The anchors of a file are read once and kept
        // for the links that name it.
        private async Task<IReadOnlySet<string>> AnchorsAsync(string path)
        {
            if (_anchors.TryGetValue(path, out IReadOnlySet<string>? known))
            {
                return known;
            }

            (string? resolved, string? text) = await ResolvedFiles
                .ReadTextAsync(_snapshot, path, _ct)
                .ConfigureAwait(false);

            IReadOnlySet<string> anchors = new HashSet<string>(StringComparer.Ordinal);
            if (resolved is not null && text is not null)
            {
                anchors = HeadingAnchors.Of(Read(text, resolved));
            }

            _anchors[path] = anchors;
            return anchors;
        }

        // True when the path names a directory of the repository: the root
        // of the repository, a directory the index tracks, a submodule the
        // index tracks and a directory of the files below the tracked
        // directory links.
        private bool IsDirectory(string path)
        {
            return path.Length is 0
                || _snapshot.IsTrackedDirectory(path)
                || IsSubmodule(path)
                || HasLinkedFile(path);
        }

        // True when the path names a submodule of the repository: a
        // gitlink is a directory of another repository, and a link to it
        // names a directory of this one.
        private bool IsSubmodule(string path)
        {
            return _snapshot.TryGetEntry(path, out IndexEntry? entry)
                && entry.IsSubmodule;
        }

        // True when the listing of the linked paths holds a file below the
        // path: the path is a directory of the repository as the harness
        // sees it.
        //
        // The listing is sorted ordinal, so the files below the path are
        // one range of it, and a binary search finds the start of the
        // range.
        private bool HasLinkedFile(string path)
        {
            IReadOnlyList<string> files = _snapshot.Linked.Files;
            string prefix = path + "/";

            int low = 0;
            int high = files.Count;
            while (low < high)
            {
                int middle = low + ((high - low) / 2);
                if (string.CompareOrdinal(files[middle], prefix) < 0)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low < files.Count && files[low].StartsWith(prefix, StringComparison.Ordinal);
        }

        // The finding of a link: the noun is "link" or "image", and the
        // URL of the link is the text the report shows. The message
        // follows the URL with a space.
        private void Add(string source, MarkdownLink link, string message)
            => Add(source, link, message, " ");

        // The finding of a link with the separator that holds its
        // message: the reason of a failure follows the URL of the link
        // with a colon, and every other message with a space.
        private void Add(string source, MarkdownLink link, string message, string separator)
        {
            string noun = link.IsImage ? "image" : "link";

            _findings.Add(DocsFinding.Create(
                RuleId,
                source,
                link.Line,
                link.Column,
                "the " + noun + " " + Sy11a.Gate.ShownText.Of(link.Url) + separator + message));
        }

        // The existence of a path of the repository: the file the path
        // names, or null when the path lies below a submodule of the
        // repository.
        //
        // The files below a gitlink are the files of another
        // repository, and the gate cannot see them: such a path
        // resolves, and the rule checks no fragment of it.
        private sealed record Existence(ResolvedFile? File)
        {
            // The existence of a path that names a file of the
            // repository.
            public static Existence OfFile(ResolvedFile file) => new(file);

            // The existence of a path below a submodule of the
            // repository.
            public static Existence OfSubmodule() => new(File: null);
        }
    }
}
