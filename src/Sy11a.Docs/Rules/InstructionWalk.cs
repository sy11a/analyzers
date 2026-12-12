using System.Globalization;
using System.Text.RegularExpressions;
using Sy11a.Docs.Repository;

namespace Sy11a.Docs.Rules;

// The files the `instructions` entries of `opencode.json` name (case
// 0009 R-051), matched against the index of the repository the way the
// loader of opencode matches them.
//
// The walk is the one of the loader: the pattern is a '/'-separated
// path, and the names it spells are the names the agent sees. A link of
// the index to a directory is followed as the directory it points at:
// the name the pattern spells below the link is the name below the
// target of the link, and the file behind the name is the regular file
// of the index that the name resolves to.
//
// A name that resolves to no regular file is a name without a file: a
// link to a directory, a dangling link and a link that leaves the
// repository are named all the same, and the file of the name is null.
internal static class InstructionWalk
{
    // The timeout of a match: the pattern of an entry is short, and a
    // match that takes a second is a pattern that is not one.
    private const int MatchTimeoutMilliseconds = 1000;

    // The leading './' of a pattern: the paths of the repository are
    // relative to its root, and the './' says the same thing. The
    // matcher of the loader drops it too (InstructionGlob), so the walk
    // and the matcher name the same files.
    private const string CurrentDirectory = "./";

    // The number of links a name may hold: a chain of more links is a
    // loop, and no directory is at the end of it. The bound is the one
    // of the resolver (SymlinkResolver.MaxLinks), so the walk and the
    // resolver agree on what a chain of links is.
    //
    // The cap is the chain bound of the resolver of the links: Linux
    // follows up to 40 links in one lookup, so opencode loads names
    // with 9 to 40 links that the gate refuses to expand, and that
    // divergence is on purpose (ruling of the review 2026-10-27,
    // #901; spec 0009 Q/A). The cap also bounds the recursion depth of
    // a pattern that spells thousands of 'loop/' segments.

    // The files the patterns name: the name of every one of them and the
    // path of the file of the index it resolves to, or null when it
    // resolves to no regular file of the repository.
    //
    // The names are sorted ordinal and every name is held once, though a
    // pattern may spell it more than one way.
    //
    // The patterns are the alternatives of the braces of one entry of
    // the config, and the one walk walks them all: the bound of the walk
    // is the bound of the entry and not the bound of one of its
    // alternatives (#861).
    //
    // The walk of one pattern is the walk of the list of the patterns
    // with the one pattern in it: the tests of the walk read the walk of
    // one pattern that way, and the rule reads the walk of the
    // alternatives of an entry (#861).
    //
    // The step limit is the seam of the tests of the bound of the walk
    // (#1024): the tests bound the walk by a count of steps and not by
    // the clock, and the limit is no part of the bounds of the gate,
    // whose callers pass none.
    public static async Task<IReadOnlyList<(string Name, string? File)>> MatchAsync(
        RepositorySnapshot snapshot,
        IReadOnlyList<string> patterns,
        CancellationToken ct,
        int? stepLimit = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(patterns);

        foreach (string pattern in patterns)
        {
            ArgumentNullException.ThrowIfNull(pattern, nameof(patterns));
        }

        // The target texts of the links of the index, read by the one
        // read of the snapshot (#901): the walk resolves its links
        // through them, and no link of a chain is read by a process of
        // its own. The first entry of the repository reads them, and
        // every entry after it asks the field of the snapshot.
        IReadOnlyDictionary<string, string> linkTexts = await snapshot.ReadAllLinkTargetsAsync(ct).ConfigureAwait(false);

        Walk walk = new(snapshot, linkTexts, stepLimit, ct);
        await walk.RunAsync(patterns).ConfigureAwait(false);

        return walk.Results();
    }

    // The patterns of a pattern: the names of a '{a,b}' group are the
    // patterns the walk runs, one after the other, and the names of a
    // group inside a name are the names of the group inside the name.
    //
    // A '{' with no '}' is the character itself, and the pattern is the
    // pattern as it is written.
    //
    // The rule that normalises the alternatives of an entry reads the
    // same expansion, so what the rule normalises and what the walk
    // matches cannot drift apart (#861).
    //
    // The expansion is a work list, not a recursion, and every string
    // it produces is counted into the bounds of the listing, so that a
    // pattern of nested groups cannot outgrow them (#901).
    internal static IReadOnlyList<string> ExpandBraces(string pattern)
    {
        // every string the expansion produces, done or still pending, and
        // the characters of them all: the bounds of the listing hold the
        // expansion too, for a '{a,b}' group doubles the patterns of every
        // group before it (#901).
        int produced = 0;
        long characters = 0;

        List<string> pending = [pattern];
        List<string> done = [];

        while (pending.Count > 0)
        {
            string current = pending[^1];
            pending.RemoveAt(pending.Count - 1);

            int open = current.IndexOf('{', StringComparison.Ordinal);
            if (open < 0)
            {
                Count(current.Length);
                done.Add(current);
                continue;
            }

            int close = CloseOf(current, open);
            if (close < 0)
            {
                // A '{' with no '}': the character itself.
                Count(current.Length);
                done.Add(current);
                continue;
            }

            string prefix = current[..open];
            string suffix = current[(close + 1)..];
            foreach (string name in Alternatives(current[(open + 1)..close]))
            {
                string expanded = prefix + name + suffix;
                Count(expanded.Length);
                pending.Add(expanded);
            }
        }

        return done;

        // The count of the expansion: a pattern is counted when it is
        // produced and again when it is finished, on the same ground as the
        // walk of a name — the walk stops earlier than the listing would,
        // never later (#901).
        void Count(int length)
        {
            produced++;
            characters += length;
            if (produced <= LinkedPaths.MaxLinkedPaths && characters <= LinkedPaths.MaxLinkedCharacters)
            {
                return;
            }

            throw new LinkedPathsLimitException(ExpansionLimitMessage());
        }
    }

    // The problem of an expansion past the bounds of the listing: the
    // message of the SY-LINKS tool problem of the expansion. It is a
    // method of its own, so that the expansion stays under the MA0051
    // 60-line cap.
    private static string ExpansionLimitMessage()
    {
        return "the instructions entry of the repository expands to more than "
            + LinkedPaths.MaxLinkedPaths.ToString("N0", CultureInfo.InvariantCulture)
            + " patterns or more than "
            + LinkedPaths.MaxLinkedCharacters.ToString("N0", CultureInfo.InvariantCulture)
            + " characters of them; the gate does not truncate the walk (case 0009 R-051)";
    }

    // The '}' that closes the '{' at the open: the braces inside it are
    // counted, so that the group of a group ends at its own '}'. The
    // answer is -1 when the '{' has no '}' at all.
    private static int CloseOf(string pattern, int open)
    {
        int depth = 0;

        for (int i = open; i < pattern.Length; i++)
        {
            if (pattern[i] is '{')
            {
                depth++;
            }
            else if (pattern[i] is '}')
            {
                depth--;
                if (depth is 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    // The names of a group: the names are separated by a ',', and a ','
    // inside a group of a group is no separator of the group.
    private static IReadOnlyList<string> Alternatives(string group)
    {
        List<string> names = [];
        int depth = 0;
        int start = 0;

        for (int i = 0; i < group.Length; i++)
        {
            char c = group[i];

            if (c is '{')
            {
                depth++;
            }
            else if (c is '}')
            {
                depth--;
            }
            else if (c is ',' && depth is 0)
            {
                names.Add(group[start..i]);
                start = i + 1;
            }
        }

        names.Add(group[start..]);

        return names;
    }

    // The segments of a pattern: the path is split on its '/', and the
    // '**' segments that follow each other are one '**', for they stand
    // for the same segments.
    private static IReadOnlyList<string> Segments(string pattern)
    {
        List<string> segments = [];

        foreach (string segment in pattern.Split('/'))
        {
            if (segment is "**" && segments.Count > 0 && segments[^1] is "**")
            {
                continue;
            }

            segments.Add(segment);
        }

        return segments;
    }

    // The matcher of a segment: the wildcards of the segment and the
    // characters themselves, as the matcher of the loader has them, and
    // the name of a child is matched as a whole.
    //
    // A name that begins with a '.' is a name like any other: the loader
    // matches it too.
    private static Regex MatcherOf(string segment)
    {
        return new Regex(
            "^" + InstructionGlob.SegmentRegex(segment) + "\\z",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
            TimeSpan.FromMilliseconds(MatchTimeoutMilliseconds));
    }

    // The name of a child below the name of its directory: the name of
    // the directory is the name the pattern spells, and the name of the
    // child is spelled below it.
    private static string Join(string name, string child)
        => name.Length is 0 ? child : name + "/" + child;

    // The length of the name of a child below the name of its directory:
    // the length of the name `Join` would build, without building it, for
    // a child the pattern may not match at all (#901).
    private static int Spelled(string name, string child)
        => name.Length is 0 ? child.Length : name.Length + 1 + child.Length;

    // The walk of the patterns of an entry, over the index of the
    // repository.
    private sealed class Walk
    {
        private readonly RepositorySnapshot _snapshot;
        private readonly CancellationToken _ct;

        // The names the walk found, and the file of the index each of
        // them resolves to.
        private readonly SortedDictionary<string, string?> _results = [with(StringComparer.Ordinal)];

        // The children of every directory the walk visited: a directory
        // is listed once, and the names below it are spelled again.
        private readonly Dictionary<string, IReadOnlyList<Child>> _listings = [with(StringComparer.Ordinal)];

        // The target texts of the links of the index: the one read of
        // the snapshot holds them for the run (#901), and the walk
        // resolves its links through them.
        private readonly IReadOnlyDictionary<string, string> _linkTexts;

        // The directories the links of the index point at: the target of
        // a link entry depends only on the path of the entry, so it is
        // asked once, however many names spell the link.
        //
        // The directory a link points at is resolved by the one helper
        // of the listing (LinkedPaths.TargetDirectory, #901), so the walk
        // and the listing cannot drift apart.
        private readonly Dictionary<string, string?> _targets = [with(StringComparer.Ordinal)];

        // The segments of the pattern the walk runs, and the matcher of
        // every one of them: the matchers are built once for the
        // pattern, and the walk of a child does not build them again.
        private readonly List<string> _segments = [];
        private readonly List<Regex> _matchers = [];

        // The number of the children the walk visited and the names it
        // spelled, with the characters of those names: the bounds of the
        // walk are the bounds of the listing.
        private int _count;
        private long _characters;

        // The work list of the walk: the steps left to take, one per name the
        // pattern may still spell below a directory. The recursion of a deep
        // index would run on the call stack, and a hand-made index may nest
        // directories deeper than any stack holds, so the walk keeps its own
        // list instead (#901); the count of the visited children bounds the
        // steps the list may hold.
        private readonly Stack<Step> _steps = new();

        // The step limit of the tests of the bound (#1024), or null when the
        // gate itself walks: the tests stop a walk past it by the count, and
        // the gate holds no limit of the kind.
        private readonly int? _stepLimit;

        public Walk(RepositorySnapshot snapshot, IReadOnlyDictionary<string, string> linkTexts, int? stepLimit, CancellationToken ct)
        {
            _snapshot = snapshot;
            _linkTexts = linkTexts;
            _stepLimit = stepLimit;
            _ct = ct;
        }

        // The names the walk found, sorted ordinal by name.
        public IReadOnlyList<(string Name, string? File)> Results()
        {
            List<(string Name, string? File)> results = [with(_results.Count)];
            foreach ((string name, string? file) in _results)
            {
                results.Add((name, file));
            }

            return results;
        }

        // The walk of the patterns of an entry: the patterns are the
        // alternatives of the braces of the entry, and the names of each
        // of them are the names of the walk.
        //
        // The patterns share the one walk: the bounds of the walk, the
        // listing of its directories and the targets of its links are the
        // bounds and the caches of the entry and not of one of its
        // alternatives (#861).
        public async Task RunAsync(IReadOnlyList<string> patterns)
        {
            foreach (string pattern in patterns)
            {
                await RunPatternAsync(pattern).ConfigureAwait(false);
            }
        }

        // The walk of one pattern of the entry: every pattern of its
        // braces is a pattern of its own, and the walk of it starts over
        // with the segments and the matchers of the pattern.
        private async Task RunPatternAsync(string pattern)
        {
            foreach (string expanded in ExpandBraces(pattern))
            {
                // The leading './' of a pattern says the root of the
                // repository, and the matcher of the loader drops it
                // (InstructionGlob): the walk names the same files.
                string source = expanded.StartsWith(CurrentDirectory, StringComparison.Ordinal)
                    ? expanded[CurrentDirectory.Length..]
                    : expanded;

                _segments.Clear();
                _matchers.Clear();

                foreach (string segment in Segments(source))
                {
                    _segments.Add(segment);
                    _matchers.Add(MatcherOf(segment));
                }

                _steps.Push(new Step(StepKind.Walk, string.Empty, string.Empty, Index: 0, ViaLink: false, Links: 0));
                while (_steps.Count > 0)
                {
                    Step step = _steps.Pop();
                    switch (step.Kind)
                    {
                        case StepKind.Walk:
                            {
                                await WalkAsync(step).ConfigureAwait(false);
                                break;
                            }

                        case StepKind.Span:
                            {
                                await SpanAsync(step).ConfigureAwait(false);
                                break;
                            }

                        default:
                            {
                                await BelowAsync(step).ConfigureAwait(false);
                                break;
                            }
                    }
                }
            }
        }

        // The walk of the segments of the pattern below a directory: the
        // name is the name the pattern spells, the directory is the
        // directory of the index the name stands for, the link says
        // that the directory is one a link points at, and the links are
        // the links the name holds so far.
        //
        // The walk of the segments below a directory is one step of the
        // work list of the walk (#901).
        private async Task WalkAsync(Step step)
        {
            string name = step.Name;
            string dir = step.Dir;
            int index = step.Index;

            if (_segments[index] is "**")
            {
                _steps.Push(new Step(StepKind.Span, name, dir, index, step.ViaLink, step.Links));
                return;
            }

            Regex matcher = _matchers[index];
            bool last = index == _segments.Count - 1;

            foreach (Child child in Children(dir))
            {
                Count(Spelled(name, child.Name));

                if (!matcher.IsMatch(child.Name))
                {
                    continue;
                }

                string childName = Join(name, child.Name);

                if (last)
                {
                    if (child.Kind is ChildKind.File or ChildKind.Symlink)
                    {
                        await EmitAsync(childName).ConfigureAwait(false);
                    }

                    continue;
                }

                if (child.Kind is ChildKind.Directory)
                {
                    _steps.Push(new Step(StepKind.Walk, childName, child.Path, index + 1, ViaLink: false, Links: step.Links));
                }
                else if (child.Kind is ChildKind.Symlink)
                {
                    await LinkChildAsync(childName, child.Path, index, step.Links).ConfigureAwait(false);
                }
            }
        }

        // The walk of a child that is a link to a directory: the link may name
        // a file of its own before a trailing '**', and the walk goes on below
        // the directory the link points at — one more link of the name, and a
        // name past the cap of the links is SY-LINKS (#901).
        private async Task LinkChildAsync(string childName, string linkPath, int index, int links)
        {
            // A link before a trailing '**': the '**' behind it
            // may stand for no segment at all, and the link is
            // then a name of the walk, as glob names it.
            if (index + 1 == _segments.Count - 1 && _segments[index + 1] is "**")
            {
                await EmitAsync(childName).ConfigureAwait(false);
            }

            string? target = DirTarget(linkPath);
            if (target is null)
            {
                return;
            }

            _steps.Push(new Step(StepKind.Walk, childName, target, index + 1, ViaLink: true, Links: EnterLink(links)));
        }

        // The span of a '**': the segment behind it is matched in the
        // directory of the span and in the directories below it, and a
        // link of the index is followed as the directory it points at
        // when the span is no longer the first segment of the pattern.
        //
        // The span of a '**' is one step of the work list of the walk
        // (#901).
        private async Task SpanAsync(Step step)
        {
            string name = step.Name;
            string dir = step.Dir;
            int index = step.Index;

            if (index == _segments.Count - 1)
            {
                // The '**' is the last segment of the pattern: it stands
                // for the files below the directory, and the name of the
                // directory itself is a name of the walk when the
                // directory is one a link points at.
                if (step.ViaLink && name.Length > 0)
                {
                    await EmitAsync(name).ConfigureAwait(false);
                }

                _steps.Push(new Step(StepKind.Below, name, dir, index, step.ViaLink, step.Links));
                return;
            }

            bool first = index is 0;

            // The '**' stands for no segment at all: the segment behind
            // it is matched in the directory itself.
            _steps.Push(new Step(StepKind.Walk, name, dir, index + 1, step.ViaLink, step.Links));

            foreach (Child child in Children(dir))
            {
                Count(Spelled(name, child.Name));

                if (child.Kind is ChildKind.Directory)
                {
                    // The '**' goes on spanning: the segment behind it
                    // is matched in the directories below.
                    _steps.Push(new Step(StepKind.Span, Join(name, child.Name), child.Path, index, ViaLink: false, Links: step.Links));
                }
                else if (child.Kind is ChildKind.Symlink && !first)
                {
                    // The span ends in one link: the segment behind it
                    // is matched in the directory the link points at.
                    string? target = DirTarget(child.Path);
                    if (target is not null)
                    {
                        _steps.Push(new Step(StepKind.Walk, Join(name, child.Name), target, index + 1, ViaLink: true, Links: EnterLink(step.Links)));
                    }
                }
            }
        }

        // The links a name holds when the walk enters the target of a
        // link: the name holds one more link, and a name of more links
        // than the cap holds is a name the walk does not expand.
        private static int EnterLink(int links)
        {
            int entered = links + 1;
            if (entered <= SymlinkResolver.MaxLinks)
            {
                return entered;
            }

            throw new LinkedPathsLimitException(
                "the instructions entry of the repository names a path of more than "
                + SymlinkResolver.MaxLinks.ToString(CultureInfo.InvariantCulture)
                + " links; the cap of the links of an instructions entry is the chain bound of the "
                + "resolver, and the gate does not expand the name (case 0009 R-051)");
        }

        // The files below a directory: the names the pattern spells
        // below it, through the real directories of the index only.
        //
        // The files below a directory are one step of the work list of
        // the walk (#901).
        private async Task BelowAsync(Step step)
        {
            string name = step.Name;
            string dir = step.Dir;

            foreach (Child child in Children(dir))
            {
                string childName = Join(name, child.Name);

                Count(childName.Length);

                if (child.Kind is ChildKind.File or ChildKind.Symlink)
                {
                    await EmitAsync(childName).ConfigureAwait(false);
                }
                else if (child.Kind is ChildKind.Directory)
                {
                    _steps.Push(new Step(StepKind.Below, childName, child.Path, step.Index, step.ViaLink, step.Links));
                }
            }
        }

        // A name of the walk: the file of the index it resolves to, and
        // the name itself in the results of the walk.
        //
        // The name was counted as a visited child before, and the emit
        // counts it again on purpose: the walk stops earlier than the
        // listing would, never later (#901).
        private async Task EmitAsync(string name)
        {
            Count(name.Length);

            _results[name] = await FileOfAsync(name).ConfigureAwait(false);
        }

        // The file of the index the name resolves to: the regular file
        // at the end of the links of the name, and null when the name
        // resolves to no regular file of the repository.
        private async Task<string?> FileOfAsync(string name)
        {
            ResolvedFile resolved = await SymlinkResolver.ResolveAsync(_snapshot, name, _linkTexts, _ct).ConfigureAwait(false);

            return resolved.Failure is SymlinkFailure.None ? resolved.Path : null;
        }

        // The tracked directory a link points at, or null when the link
        // points at no directory of the index: a dangling link, a link
        // that leaves the repository, a link to a file and a link that
        // points at itself are no directories.
        //
        // The target of a link entry depends only on the path of the
        // entry, so it is asked once and kept: a name that spells the
        // link again asks the answer and not the index.
        private string? DirTarget(string linkPath)
        {
            if (_targets.TryGetValue(linkPath, out string? known))
            {
                return known;
            }

            string? target = null;
            if (_snapshot.TryGetEntry(linkPath, out IndexEntry? entry)
                && entry.IsSymlink
                && _linkTexts.TryGetValue(linkPath, out string? text))
            {
                target = LinkedPaths.TargetDirectory(_snapshot, linkPath, text, _linkTexts)?.Directory;
            }

            _targets[linkPath] = target;

            return target;
        }

        // The children of a directory of the index: the names below it,
        // and the kind of every one of them.
        private IReadOnlyList<Child> Children(string dir)
        {
            if (_listings.TryGetValue(dir, out IReadOnlyList<Child>? listing))
            {
                return listing;
            }

            listing = ListingOf(dir);
            _listings[dir] = listing;

            return listing;
        }

        // The children of a directory of the index, as a range of the
        // sorted index instead of a scan of it: the index is sorted by
        // path, so the entries below the directory are one contiguous
        // range of it, and the children of the directory are the first
        // entries of the range.
        private IReadOnlyList<Child> ListingOf(string dir)
        {
            IReadOnlyList<IndexEntry> entries = _snapshot.Entries;
            string prefix = dir.Length is 0 ? string.Empty : dir + "/";

            List<Child> children = [];
            int at = LinkedPaths.LowerBound(entries, prefix);

            while (at < entries.Count)
            {
                string path = entries[at].Path;
                if (!path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    break;
                }

                string remainder = path[prefix.Length..];
                int slash = remainder.IndexOf('/', StringComparison.Ordinal);

                if (slash < 0)
                {
                    IndexEntry entry = entries[at];
                    if (entry.IsRegular)
                    {
                        children.Add(new Child(remainder, path, ChildKind.File));
                    }
                    else if (entry.IsSymlink)
                    {
                        children.Add(new Child(remainder, path, ChildKind.Symlink));
                    }

                    // A gitlink is a directory of another repository: it
                    // is no file of this one, and it adds nothing.
                    at++;
                    continue;
                }

                string name = remainder[..slash];
                string childPath = prefix + name;

                // The entries below the child are no children of it: the
                // walk of the directory is the walk of the entries below
                // it. The range below the child ends before the first
                // path at or past `childPath + "0"`: '0' is the character
                // right after '/', so the jump skips the whole range.
                at = LinkedPaths.LowerBound(entries, childPath + "0");

                if (children.Count > 0 && children[^1].Name == name)
                {
                    // A name that is a file of the index and a directory
                    // of it is a conflict git refuses to write, and the
                    // file wins: the index holds the file.
                    continue;
                }

                children.Add(new Child(name, childPath, ChildKind.Directory));
            }

            return children;
        }

        // One more child visited and one more name spelled, with the
        // characters of that name, counted into the bounds of the walk:
        // past either bound the walk stops with the SY-LINKS tool
        // problem, for the walk is never cut, and the step limit of the
        // tests of the bound (#1024) stops it after, by the count.
        private void Count(int characters)
        {
            _count++;
            _characters += characters;
            if (_count > LinkedPaths.MaxLinkedPaths || _characters > LinkedPaths.MaxLinkedCharacters)
            {
                throw new LinkedPathsLimitException(
                    "the walk of the instructions of the repository spells more than "
                    + LinkedPaths.MaxLinkedPaths.ToString("N0", CultureInfo.InvariantCulture)
                    + " paths or more than "
                    + LinkedPaths.MaxLinkedCharacters.ToString("N0", CultureInfo.InvariantCulture)
                    + " characters; the gate does not truncate the walk (case 0009 R-051)");
            }

            CountStepLimit();
        }

        // The step limit of the tests of the bound (#1024): past it the
        // walk stops by the count, in the shape of a bound thrown from
        // outside; it is no bound of the gate, which passes none.
        private void CountStepLimit()
        {
            int limit = _stepLimit ?? int.MaxValue;
            if (_count <= limit)
            {
                return;
            }

            throw new OperationCanceledException(
                "the walk spelled more than "
                + limit.ToString("N0", CultureInfo.InvariantCulture)
                + " paths, past the step limit of the tests of the bound (#1024)");
        }
    }

    // A child of a directory of the index: the name of it, the path of
    // the index it is at, and what it is.
    private sealed record Child(string Name, string Path, ChildKind Kind);

    // One step of the walk list: which of the three walks it is, the name
    // the pattern has spelled, the directory of the index the name stands
    // for, the segment of the pattern behind it, whether a link points at
    // that directory, and the links the name holds so far (#901).
    private sealed record Step(StepKind Kind, string Name, string Dir, int Index, bool ViaLink, int Links);

    // The three walks of the list: the segment walk, the span of a '**'
    // and the files below a directory (#901).
    private enum StepKind
    {
        Walk,
        Span,
        Below,
    }

    // What a child of a directory of the index is: a real directory of
    // the index, a regular file of it, or a link of it.
    private enum ChildKind
    {
        Directory,
        File,
        Symlink,
    }
}
