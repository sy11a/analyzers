namespace Sy11a.Gate.Affected;

// The change profile mode gates (R-010/R-011): everything from
// merge-base(HEAD, <base>) to the working tree — committed, staged and
// unstaged changes alike — plus the untracked files the caller counted in.
// BaseRef is the ref as given (profile mode has no origin/HEAD fallback),
// BaseSha its merge base with HEAD, Lines the head-side changed lines with
// renames detected, so a renamed file counts by its edited lines under its
// new path.
// Renames is the head-to-base path map for renamed files: keys are the
// normalised head paths (matching ChangedLines; '\\' → '/' on every OS),
// values the raw base paths git printed (no '/'-normalisation: on Linux
// and macOS '\\' is a legal file-name character, and git cat-file blob
// <sha>:<path> needs the path git printed). Only renames have entries:
// added, deleted and modified files do not. Empty by default, so callers
// that do not care about the base path see no change.
public sealed record WorkingTreeChange(string BaseRef, string BaseSha, ChangedLines Lines)
{
    public IReadOnlyDictionary<string, string> Renames { get; init; }
        = new Dictionary<string, string>(StringComparer.Ordinal);

    // The path to pass to `git cat-file blob <BaseSha>:<path>` for a head
    // path:
    //   - a renamed file → its raw old path;
    //   - a file that Lines.IsWholeFile reports as whole-file (added,
    //     untracked, or a collapsed pair of raw keys) → null — it counts
    //     as new and has no base text;
    //   - any other changed file, or a file not in the change at all →
    //     Lines.GetDiskPath (the raw git path; the unchanged input when
    //     the file is not in the change).
    // The order matters: a rename whose head key collapsed with another
    // raw key is WholeFile in ChangedLines, and the method then returns
    // null (whole-file wins, fail closed) rather than the base path.
    public string? GetBasePath(string path)
    {
        if (Lines.IsWholeFile(path))
        {
            return null;
        }

        if (Renames.TryGetValue(path.Replace('\\', '/'), out string? oldPath))
        {
            return oldPath;
        }

        return Lines.GetDiskPath(path);
    }
}
