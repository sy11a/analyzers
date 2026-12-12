namespace Sy11a.Gate.Affected;

// The changed lines of a diff, per repository-relative path. Keys are
// repository-relative and '/'-separated on every OS: the constructor
// normalises every input key once ('\\' -> '/', all OSes) into a new
// dictionary under the repository's own case rule
// (PathHelper.PathCaseComparerFor — git's core.ignorecase, read once
// per repository root) so the form PathHelper.MakeRepoRelative (the
// SARIF path normalisation), the diff parser and the untracked-file
// loop all produce is one shape, even on Linux and macOS where '\\' is
// a legal file-name character, and a path spelled with another case is
// neither a second entry nor a miss where the repository folds case.
// Two raw keys that collapse to one ('a\\b.cs' and 'a/b.cs', or two
// spellings that differ only in case) merge into a single entry with
// WholeFile: true — fail closed: the whole file counts as changed
// whether the collapsing pair comes from git, the untracked loop, or
// both.
// Line ranges are on the head side, 1-based and inclusive; new and
// untracked files carry the WholeFile flag.
// ChangedFileLines.Deletions carries the head-side positions of zero-count
// hunks; TouchesOrDeletesWithin widens a body-span query to count them too,
// so a method whose only change is removed lines still counts as touched
// (R-070: symbols whose bodies changed). Touches stays unchanged so R-080
// (changed-lines coverage) keeps iterating only the added or modified head
// lines in Ranges — the deletion points never extend a range, never pull in
// unchanged neighbouring lines.
// GetDiskPath reverses the normalisation for callers that must read the
// file from disk: when the normalised key was seen under its own name
// (the '/' file git sees), that path is returned; when only a raw key
// with backslashes (e.g. 'App\a\b.cs', a legal file-name character on
// Linux and macOS) was seen, that raw key is returned so the read finds
// the file on disk.
public sealed class ChangedLines
{
    private readonly Dictionary<string, List<string>> _rawKeysByNormalised;
    private readonly StringComparison _comparison;

    public ChangedLines(IReadOnlyDictionary<string, ChangedFileLines> files, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        _comparison = PathHelper.PathCaseComparisonFor(repositoryRoot);
        StringComparer comparer = StringComparer.FromComparison(_comparison);
        Dictionary<string, ChangedFileLines> normalised = [with(comparer)];
        Dictionary<string, List<string>> rawKeysByNormalised = [with(comparer)];
        foreach (KeyValuePair<string, ChangedFileLines> entry in files)
        {
            string raw = entry.Key;
            string key = NormalizePath(raw);
            if (normalised.TryGetValue(key, out ChangedFileLines? existing))
            {
                // Two raw keys collapsed to one — fail closed: the whole file
                // counts as changed. Any narrower ranges from either side are
                // discarded, since a stricter union could miss the change that
                // brought the two shapes together.
                // A gitlink flag on either side survives the collapse, so
                // imports under that submodule still count as new.
                normalised[key] = new ChangedFileLines(WholeFile: true, [])
                {
                    Deletions = [],
                    IsGitlink = existing.IsGitlink || entry.Value.IsGitlink,
                };
            }
            else
            {
                normalised[key] = entry.Value;
            }

            // Keep every raw key the map was built from (git's raw
            // repository-relative path, in the order it was seen), so
            // GetDiskPath can reverse the normalisation for disk I/O.
            // A single key gives the disk path verbatim; a collapsed
            // pair gives GetDiskPath the choice between the two shapes.
            if (!rawKeysByNormalised.TryGetValue(key, out List<string>? raws))
            {
                raws = [];
                rawKeysByNormalised[key] = raws;
            }

            raws.Add(raw);
        }

        Files = normalised;
        _rawKeysByNormalised = rawKeysByNormalised;
    }

    public IReadOnlyDictionary<string, ChangedFileLines> Files { get; }

    public bool IsChanged(string path) => Files.ContainsKey(NormalizePath(path));

    public bool Touches(string path, int startLine, int endLine)
    {
        if (!Files.TryGetValue(NormalizePath(path), out ChangedFileLines? change))
        {
            return false;
        }

        if (change.WholeFile)
        {
            return true;
        }

        foreach (ChangedLineRange range in change.Ranges)
        {
            if (range.EndLine >= startLine && range.StartLine <= endLine)
            {
                return true;
            }
        }

        return false;
    }

    // Like Touches, but a pure-deletion point c also counts when the body
    // covers it (startLine <= c < endLine). A deletion right after the body's
    // closing line is outside the body. The deletion list is a head-side line
    // number from `@@ -a,b +c,0 @@`; c = 0 (a deletion before line 1) is
    // outside every body.
    public bool TouchesOrDeletesWithin(string path, int startLine, int endLine)
    {
        if (!Files.TryGetValue(NormalizePath(path), out ChangedFileLines? change))
        {
            return false;
        }

        if (change.WholeFile)
        {
            return true;
        }

        foreach (ChangedLineRange range in change.Ranges)
        {
            if (range.EndLine >= startLine && range.StartLine <= endLine)
            {
                return true;
            }
        }

        foreach (int c in change.Deletions)
        {
            if (c >= startLine && c < endLine)
            {
                return true;
            }
        }

        return false;
    }

    // Public so callers don't index Files with their own normalisation; the
    // lookup keys are already '/'-separated on every OS.
    public bool IsWholeFile(string path)
        => Files.TryGetValue(NormalizePath(path), out ChangedFileLines? change) && change.WholeFile;

    // True when `path` is or lies under a changed gitlink (git mode 160000,
    // a submodule the diff moved to another commit, added or removed). The
    // superproject's diff holds only the gitlink itself — no file inside
    // the submodule ever appears under its own path — so a caller judging
    // such a file by its per-line ranges would judge on lines that never
    // changed. Segment boundaries hold ("sub" covers "sub/x", not "subx")
    // and the case rule is the map's own (_comparison, the repository's).
    public bool IsUnderChangedGitlink(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string key = NormalizePath(path);
        foreach (KeyValuePair<string, ChangedFileLines> entry in Files)
        {
            if (entry.Value.IsGitlink
                && (key.Equals(entry.Key, _comparison)
                    || key.StartsWith(entry.Key + "/", _comparison)))
            {
                return true;
            }
        }

        return false;
    }

    // The path to use when reading a changed file from disk:
    //   - the normalised key when the normalised key itself is one of the
    //     raw keys the map was built from (the '/' file git sees; in a
    //     collapsed pair 'a\b.cs' + 'a/b.cs' this picks 'a/b.cs', the one
    //     MSBuild compiles);
    //   - the single raw key behind the normalised key otherwise (e.g.
    //     'App\a\b.cs' on Linux or macOS, where '\' is a legal file-name
    //     character and the read needs the literal backslash name);
    //   - `path` unchanged when the normalised key is not in the map.
    public string GetDiskPath(string path)
    {
        string key = NormalizePath(path);
        if (!_rawKeysByNormalised.TryGetValue(key, out List<string>? raws))
        {
            return path;
        }

        if (raws.Contains(key, StringComparer.Ordinal))
        {
            return key;
        }

        return raws[0];
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/');
}
