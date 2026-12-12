namespace Sy11a.Gate.Affected;

// The changed lines of one file. WholeFile is set for new and untracked files,
// where every head line is new; a deleted file has no head ranges at all but is
// still listed, so it counts as changed.
// Deletions lists the head-side positions of pure-deletion hunks — git's
// `@@ -a,b +c,0 @@`. Each c names the place the deletion occupies on the head
// side: between lines c and c+1 of the new file (c = 0: before line 1).
// ChangedMethodFinder widens
// its body-span query to count them (a method whose only change is a removed
// guard clause counts as changed, R-070); Ranges stays the changed-lines
// coverage source (R-080), so the deletion points do not pull in unchanged
// neighbouring lines.
public sealed record ChangedFileLines(bool WholeFile, IReadOnlyList<ChangedLineRange> Ranges)
{
    public IReadOnlyList<int> Deletions { get; init; } = [];

    // True when the entry is a gitlink (git mode 160000, a submodule) the
    // diff moved to another commit, added or removed: no file of the
    // superproject changed, yet every file under the path may have — the
    // superproject's diff holds only the gitlink, never a path inside it.
    // ChangedLines.IsUnderChangedGitlink is the query callers run for that.
    public bool IsGitlink { get; init; }
}
