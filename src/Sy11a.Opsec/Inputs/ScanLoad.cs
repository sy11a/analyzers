using Sy11a.Gate.GitProcess;

namespace Sy11a.Opsec.Inputs;

// The scan set of one mode (R-003): the index entries whose blobs the run scans, the
// symbolic links whose target blobs it reads beside them, and the gitlinks whose content
// it skips and counts - their paths scanned, their blobs nonexistent (R-004). Nothing
// staged is the empty set - a clean exit 0 with an empty report.
//
// The index itself is the run's own word: a run git handed an index to
// (GIT_INDEX_FILE, InheritedIndex - M1, and n7 of the review over #1307 in
// the whole-index mode too: a hook that runs `check --full` reads the index
// of the commit it is refused for, not the stale default) reads that index
// in either mode, and a run git handed none reads the default one; the
// shared strip of the inherited words (GitEnvironment) is not this load's
// to change, this load alone opts in.
internal static class ScanLoad
{
    // The listing of the whole index beside the scan set of the mode: the settings view of
    // the index (IndexSettingsView) reads the tracked settings file from it, so the run
    // lists the index once and both readers - the settings and the scan - read the same
    // index, in either mode.
    internal sealed record Outcome(ScanSet Set, IReadOnlyList<IndexEntry> Index);

    // What one git of these reads may answer and how long it may run: the listings of a
    // large index are real output, so the caps are the shared generous ones of the gate's
    // path listings (GitChanges) - and finite: a git that outruns them is killed with its
    // tree and the read fails closed.
    private const long MaxOutputBytes = 512L * 1024 * 1024;

    private static readonly TimeSpan _deadline = TimeSpan.FromMinutes(10);

    // Everything but the deletions (R-003): a status letter git does not answer today - a
    // type change T between file and symbolic link, an unmerged U a conflict leaves - is
    // scanned by default, not quietly left out; only a deleted path has no index blob to
    // read. The unmerged paths reach the scan below, which reads one blob per path at its
    // highest stage, as the whole-index mode does.
    // --ignore-submodules=none (m6): the diff honours the repository's submodule ignore
    // config otherwise (diff.ignoreSubmodules, a submodule's ignore of .gitmodules), and a
    // config that says all would hide a moved gitlink from this listing - a staged path
    // like any other. none turns every ignore off; the gitlink's content is still skipped
    // and counted, as the set below does.
    private static readonly string[] _stagedArguments =
        ["diff", "--cached", "--name-only", "--diff-filter=d", "--ignore-submodules=none", "-z"];

    private static readonly string[] _indexArguments = ["ls-files", "-s", "-z"];

    public static async Task<Outcome> LoadAsync(string repositoryRoot, bool staged, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        // The words of both index reads: the caps and the deadline, plus the
        // index git handed the run (InheritedIndex, M1 and n7) in either mode,
        // as the one allowlisted environment word of the children that read
        // the index (the listing and, in the staged mode, the diff read the
        // same one, whichever index it is). A value that does not validate
        // refuses here, before a git starts: the load never falls back to the
        // default .git/index behind a handed one, in either mode.
        BoundedGit.GitRunOptions options = new(MaxOutputBytes, _deadline);
        string? inherited = await InheritedIndex.ResolveAsync(repositoryRoot, ct).ConfigureAwait(false);
        if (inherited is { } indexFile)
        {
            options = options with
            {
                ExtraEnvironment = [new(InheritedIndex.VariableName, indexFile)],
            };
        }

        string indexCommand = GitCommandText.Of(_indexArguments);
        IReadOnlyList<IndexEntry> index = IndexEntries.Parse(
            await GitRunText.RunAsync(repositoryRoot, _indexArguments, options, ct).ConfigureAwait(false),
            indexCommand);

        // The staged paths of the not-deleted filter (R-003): the paths of every side of
        // the index-to-HEAD diff but the deleted ones. Content is always the index
        // blob, never the working-tree file.
        HashSet<string>? stagedPaths = null;
        if (staged)
        {
            string diffCommand = GitCommandText.Of(_stagedArguments);
            string diff = await GitRunText.RunAsync(repositoryRoot, _stagedArguments, options, ct).ConfigureAwait(false);
            stagedPaths = StagedPathsOf(diff, diffCommand);
        }

        // One entry per path: the index lists up to three stages of an unmerged path besides
        // its resolved stage 0, and the scan reads one blob per path - stage 0 when the path
        // is resolved, else the highest stage, a deterministic choice that never merges two
        // versions into one scan (R-003: every index entry is scanned, each exactly once).
        Dictionary<string, IndexEntry> byPath = [with(StringComparer.Ordinal)];
        foreach (IndexEntry entry in index)
        {
            if (stagedPaths?.Contains(entry.Path) is false)
            {
                continue;
            }

            if (byPath.TryGetValue(entry.Path, out IndexEntry? seen) && seen is not null && !Prefer(entry, seen))
            {
                continue;
            }

            byPath[entry.Path] = entry;
        }

        return new Outcome(SetOf(byPath.Values), index);
    }

    // The listing's entries, one per path, as the scan's set: the file blobs, the symbolic
    // links whose target blobs the scan reads beside them (R-004), and the gitlinks whose
    // content it skips and whose paths it scans - in the path order git was asked for, so
    // two runs on the same index give the same scan.
    private static ScanSet SetOf(IEnumerable<IndexEntry> entries)
    {
        List<IndexEntry> blobs = [];
        List<IndexEntry> gitlinks = [];
        List<IndexEntry> symlinks = [];
        foreach (IndexEntry entry in entries.OrderBy(static entry => entry.Path, StringComparer.Ordinal))
        {
            // A gitlink (a submodule) has no blob to read - its object is a commit of
            // another repository - but its PATH is tracked content (R-004): the entry
            // stays in the set for the path scan alone, and the header counts it as the
            // content skip it is.
            if (entry.IsGitlink)
            {
                gitlinks.Add(entry);
                continue;
            }

            // A symbolic link's blob is its target path, and that text is tracked content
            // (R-004): the link stays in the set beside the blobs, to be read through the
            // same batch and scanned like a one-line text file - never followed on disk.
            if (entry.IsSymbolicLink)
            {
                symlinks.Add(entry);
                continue;
            }

            blobs.Add(entry);
        }

        return new ScanSet(blobs, gitlinks, symlinks);
    }

    // Whether the entry is the one to scan for its path: the resolved stage 0 always wins;
    // between the unmerged stages the highest number does.
    private static bool Prefer(IndexEntry candidate, IndexEntry seen)
        => candidate.Stage is 0 || (seen.Stage is not 0 && candidate.Stage > seen.Stage);

    // The -z path listing of the diff: every NUL-terminated path, an empty record before the
    // end an answer that does not parse.
    private static HashSet<string> StagedPathsOf(string output, string command)
    {
        HashSet<string> paths = [with(StringComparer.Ordinal)];
        string[] records = output.Split('\0');
        for (int i = 0; i < records.Length; i++)
        {
            string record = records[i];
            if (record.Length is 0)
            {
                if (i != records.Length - 1)
                {
                    throw new GitReadException($"{command}: answered an empty path before the end");
                }

                continue;
            }

            paths.Add(record);
        }

        return paths;
    }
}
