namespace Sy11a.Test;

// The executable-line hits of a set of Cobertura reports, keyed by
// repository-relative path (forward slashes, ordinal); per file, a line
// number to its hit count. A line counts as covered when its hit count
// is > 0. The outer and inner maps are immutable: the constructor
// copies them, so a later mutation of the caller's dictionaries cannot
// reach a FileCoverage that has escaped into the rule. Branches carries
// the per-line branch hit counts the parser kept (R-082); callers that
// build a coverage without branch data pass null, which the constructor
// turns into an empty map.
internal sealed class FileCoverage
{
    public FileCoverage(IDictionary<string, Dictionary<int, int>> files)
        : this(files, branches: null)
    {
    }

    public FileCoverage(
        IDictionary<string, Dictionary<int, int>> files,
        IDictionary<string, Dictionary<int, BranchCount>>? branches)
    {
        ArgumentNullException.ThrowIfNull(files);
        Dictionary<string, IReadOnlyDictionary<int, int>> fileCopy = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, Dictionary<int, int>> entry in files)
        {
            Dictionary<int, int> inner = [with(entry.Value)];
            fileCopy[entry.Key] = inner;
        }

        Files = fileCopy;

        Dictionary<string, IReadOnlyDictionary<int, BranchCount>> branchCopy = [with(StringComparer.Ordinal)];
        if (branches is not null)
        {
            foreach (KeyValuePair<string, Dictionary<int, BranchCount>> entry in branches)
            {
                Dictionary<int, BranchCount> inner = [with(entry.Value)];
                branchCopy[entry.Key] = inner;
            }
        }

        Branches = branchCopy;
    }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<int, int>> Files { get; }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<int, BranchCount>> Branches { get; }

    // The union of the given coverages: a file can appear in the reports of
    // several test projects (two test projects cover one library), and its
    // per-line hit counts merge to the maximum. The per-line branch maximums
    // approximate the union of covered branches: the maximum of (c, t) over
    // two reports is at most the union of covered branches, at least the
    // count any single report measured, and a value the small-tier rule can
    // read without walking every test's Cobertura separately.
    public static FileCoverage Merge(IEnumerable<FileCoverage> coverages)
    {
        ArgumentNullException.ThrowIfNull(coverages);
        Dictionary<string, Dictionary<int, int>> merged = [with(StringComparer.Ordinal)];
        Dictionary<string, Dictionary<int, BranchCount>> mergedBranches = [with(StringComparer.Ordinal)];
        foreach (FileCoverage coverage in coverages)
        {
            foreach (KeyValuePair<string, IReadOnlyDictionary<int, int>> file in coverage.Files)
            {
                if (!merged.TryGetValue(file.Key, out Dictionary<int, int>? lines))
                {
                    lines = [];
                    merged[file.Key] = lines;
                }

                foreach (KeyValuePair<int, int> line in file.Value)
                {
                    _ = lines.TryGetValue(line.Key, out int hits);
                    lines[line.Key] = Math.Max(hits, line.Value);
                }
            }

            foreach (KeyValuePair<string, IReadOnlyDictionary<int, BranchCount>> file in coverage.Branches)
            {
                if (!mergedBranches.TryGetValue(file.Key, out Dictionary<int, BranchCount>? lines))
                {
                    lines = [];
                    mergedBranches[file.Key] = lines;
                }

                foreach (KeyValuePair<int, BranchCount> line in file.Value)
                {
                    BranchCount effective = line.Value;
                    if (lines.TryGetValue(line.Key, out BranchCount? existing))
                    {
                        effective = new BranchCount(
                            Math.Max(existing.Covered, line.Value.Covered),
                            Math.Max(existing.Total, line.Value.Total));
                    }

                    lines[line.Key] = effective;
                }
            }
        }

        return new FileCoverage(merged, mergedBranches);
    }
}
