using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Variants;
using Sy11a.Gate.Workspace;

namespace Sy11a.Lint.Cli.Profile;

// 0006 step 4 plan items 17 to 19 (S4): the per-file habit judge (case 0006
// R-044, judgement). For each changed file (one per WorkingTreeChange),
// judges every variant counter of the registry on the base and head texts
// of the file, builds a ProfileHabits with the per-file families and the
// deviation warnings, and returns it. The judge is the lint's only caller
// of FileHabit.Judge (and of GitChanges.ReadAtAsync in this step): a
// git failure (AffectedException) propagates the same way the change
// computation's failures do.
//
// Files are walked in ChangedLines key order; the keys are already
// repository-relative and '/'-separated, and that is the form the
// resulting warnings carry (the report expects the same shape). A file
// outside the C# filter or one of the skip cases below contributes no
// entry to the result: a new file (whole-file or null base path) follows
// the house (no habit), a deleted file (no head text on disk) cannot be
// judged, an over-sized file is skipped rather than parsed in the hope it
// is well-formed.
internal static class ProfileHabitStep
{
    // One MiB is a hard ceiling on the head text the step reads. The same
    // budget the policy globalconfigs the package restore reads use
    // (ProfilePackage.MaxProfileFileBytes): a C# source file over the
    // budget is skipped, since parsing it in any reasonable time is out
    // of scope and the judgement for it would not reflect what the
    // operators actually write. Smaller than Roslyn's own parser ceiling
    // on purpose - a 1 MiB C# file is almost certainly generated.
    private const long MaxFileBytes = 1L * 1024 * 1024;

    // The judge. Iterates the change's files in ChangedLines key order,
    // filters to `.cs`, skips the new / deleted / over-sized cases, and
    // calls FileHabit.Judge on the loaded texts. The warnings are
    // flattened across every file and sorted at the end; the per-file
    // file habits are kept on the result so Drops can answer without
    // touching the WorkingTreeChange. The Roslyn parse lives inside
    // FileHabit.Judge, so the judge does not import Microsoft.CodeAnalysis.
    public static async Task<ProfileHabits> JudgeAsync(
        string repositoryRoot,
        WorkingTreeChange change,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(change);

        List<ProfileFinding> warnings = [];
        Dictionary<string, IReadOnlyList<FileHabitFamily>> files = [with(StringComparer.Ordinal)];

        foreach (string path in change.Lines.Files.Keys)
        {
            ct.ThrowIfCancellationRequested();

            (string? baseText, string? headText) = await TryLoadPairAsync(repositoryRoot, change, path, ct).ConfigureAwait(false);
            if (baseText is null || headText is null)
            {
                continue;
            }

            // The change's Touches is the predicate: 1-based, inclusive
            // on both ends, returns true for any line in any changed
            // range of `path`. FileHabit.Judge's predicate takes a single
            // line, so the call sites [line, line] collapse to the same
            // shape.
            IReadOnlyList<FileHabitFamily> families = FileHabit.Judge(
                baseText,
                headText,
                line => change.Lines.Touches(path, line, line),
                VariantCounters.All,
                CensusPolicy.VariantShare,
                ct);

            if (families.Count is 0)
            {
                continue;
            }

            // The per-file families are kept so Drops can answer without
            // holding the WorkingTreeChange. The whole-file flag is
            // already filtered above, so a file with no families has no
            // entry in the result. The drop check finds the family's
            // DroppableSites inside the entry; the changed-line ranges
            // belong to WorkingTreeChange and are no longer needed once
            // a head site survives `isChangedLine` in FileHabit.Judge.
            files[path] = families;
            warnings.AddRange(ToWarnings(path, families, RuleKinds.Embedded));
        }

        warnings.Sort(WarningComparer.Instance);

        return new ProfileHabits(warnings, files);
    }

    // Loads the base and head texts of one path. Returns the pair when
    // both succeed; returns (null, ?) or (?, null) for every skip case:
    //   - `path` is not a `.cs` file under the repository: the loop's
    //     filter, so neither text is read;
    //   - `path` is whole-file (or a collapsed rename whose GetBasePath
    //     is null): the house applies, no habits are recorded;
    //   - the head text is missing on disk, the head path is not a
    //     regular file (a symlink, a reparse point, a device), the head
    //     file is over the one-MiB budget, or the head disk path
    //     escapes the repository root: cannot be judged;
    //   - the base ref has no entry for `path` (e.g. the rename's old
    //     path is wrong) or its text is over the one-MiB budget: skip
    //     rather than guess.
    // The head read is done BEFORE the base read so a deleted file (no
    // head text on disk) never costs a `git cat-file`. A git failure
    // surfaces here as AffectedException, the way the change
    // computation's failures do.
    private static async Task<(string? BaseText, string? HeadText)> TryLoadPairAsync(
        string repositoryRoot,
        WorkingTreeChange change,
        string path,
        CancellationToken ct)
    {
        if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return (null, null);
        }

        // A new file (whole-file flag or a collapsed rename whose
        // GetBasePath is null): no base text to compare against; the
        // file follows the house. The whole-file check is first so the
        // rename collapse (whole-file wins, GetBasePath returns null)
        // is handled once.
        if (change.Lines.IsWholeFile(path))
        {
            return (null, null);
        }

        string? basePath = change.GetBasePath(path);
        if (basePath is null)
        {
            return (null, null);
        }

        // Read the head first so a deleted file (no head text on disk)
        // does not cost a `git cat-file`. TryReadHeadTextAsync also rejects
        // a head path that escapes the repository root.
        string? headText = await TryReadHeadTextAsync(repositoryRoot, change, path, ct).ConfigureAwait(false);
        if (headText is null)
        {
            return (null, null);
        }

        // Base text at the merge-base SHA. A null return from
        // GitChanges.ReadAtAsync means the path names no file at that
        // ref - skip rather than guess.
        string? baseText = await GitChanges.ReadAtAsync(repositoryRoot, change.BaseSha, basePath, ct).ConfigureAwait(false);
        if (baseText is null)
        {
            return (null, null);
        }

        // An oversized base text is skipped too (the head text already
        // passed the same budget on disk). The budget is in bytes, so the
        // text is measured as UTF-8 bytes, not as chars (#575 item 1).
        if (Encoding.UTF8.GetByteCount(baseText) > MaxFileBytes)
        {
            return (null, null);
        }

        return (baseText, headText);
    }

    // Builds the deviation warnings for one file. The family's Variant,
    // Share, and the head site's Variant are flattened into the same
    // message shape the report already prints for habit findings, and
    // the site's HabitSpan is the 1-based start/end line and column the
    // report's SARIF locations carry - deviation.Span is already 1-based,
    // there is no Roslyn 0-based conversion to undo here. Returns an
    // empty list when `families` contains no deviations (the caller
    // already filtered the empty-families case above, so this is just
    // the no-deviations branch).
    //
    // The warning's rule id is the rule that would have reported the
    // deviating variant: the one rule of the family whose `reports` in
    // rule-kinds.json names it (#575 item 3). When no rule or more than one
    // does, the family id stands in as the rule id and the message says so.
    internal static List<ProfileFinding> ToWarnings(
        string path,
        IReadOnlyList<FileHabitFamily> families,
        RuleKinds kinds)
    {
        List<ProfileFinding> warnings = [];
        foreach (FileHabitFamily family in families)
        {
            foreach (FileHabitDeviation deviation in family.Deviations)
            {
                // Share as a whole percent: a single integer percent
                // rounded away from zero (MetricEvaluator's same shape),
                // so 0.7523 becomes "75" and "75%" reads as a familiar
                // fraction. The invariant culture keeps a non-Locale
                // build consistent.
                int percent = (int)Math.Round(family.Share * 100, MidpointRounding.AwayFromZero);
                IReadOnlyList<string> reporting = kinds.RulesReporting(family.Family, deviation.Variant);
                string ruleId = reporting.Count is 1 ? reporting[0] : family.Family;
                string message = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: this file uses {1} at {2}% of its sites at the base ref; this site uses {3}",
                    family.Family,
                    family.Variant,
                    percent,
                    deviation.Variant);
                if (reporting.Count is not 1)
                {
                    message += string.Format(
                        CultureInfo.InvariantCulture,
                        " (no single rule reports {0}, so the family id stands in for the rule id)",
                        deviation.Variant);
                }

                warnings.Add(new ProfileFinding(
                    RuleId: ruleId,
                    Level: "warning",
                    Message: message,
                    Path: path,
                    StartLine: deviation.Span.StartLine,
                    StartColumn: deviation.Span.StartColumn,
                    EndLine: deviation.Span.EndLine,
                    EndColumn: deviation.Span.EndColumn,
                    Kind: "consistency",
                    Effect: "warn"));
            }
        }

        return warnings;
    }

    // Reads the head-side text of a changed file from disk under
    // `repositoryRoot`. Returns null in every skip case:
    //   - the disk path (Lines.GetDiskPath reverses the '/' normalisation
    //     for cases like `App\a\b.cs` on Linux/macOS where '\\' is a
    //     legal file-name character) contains a `.` or `..` segment,
    //     or the path resolved under the root escapes the root: refuse
    //     to read outside the repository;
    //   - the file does not exist on disk (a deleted file in the change,
    //     with the file's `IsWholeFile` false and no head ranges: a
    //     deletion has no head text);
    //   - the file is not a regular file (a symlink, a reparse point, a
    //     device) - the same shape check the package restore uses
    //     before it reads bytes;
    //   - the file's length exceeds the one-MiB budget.
    // The FileInfo stat, the attribute / symlink / length checks, and
    // the ReadAllTextAsync call are all inside one try; an IOException
    // or UnauthorizedAccessException from any of them returns null - the
    // habit judgement is advisory, never blocking, so a flaky disk or a
    // locked file just skips the file rather than failing the run.
    private static async Task<string?> TryReadHeadTextAsync(
        string repositoryRoot,
        WorkingTreeChange change,
        string path,
        CancellationToken ct)
    {
        // The disk path is the raw form git / the OS uses, not the
        // '-normalised ChangedLines key (PathHelper.CombineUnderRoot turns
        // it into the OS path). GetDiskPath reverses the normalisation for
        // cases like `App\a\b.cs` on Linux/macOS where '\\' is a legal
        // file-name character.
        string diskPath = change.Lines.GetDiskPath(path);
        // #841: on Unix a file name may legitimately hold `\`, so only a relative segment refuses the read here.
        if (PathHelper.TryFindUntrustedSpelling(diskPath, out UntrustedSpelling reason)
            && reason is UntrustedSpelling.RelativeSegment)
        {
            return null;
        }

        string fullPath = Path.GetFullPath(PathHelper.CombineUnderRoot(repositoryRoot, diskPath));
        if (!PathHelper.IsUnder(fullPath, repositoryRoot))
        {
            return null;
        }

        try
        {
            FileInfo info = new(fullPath);
            if (!IsReadableRegularFile(info, repositoryRoot))
            {
                return null;
            }

            return await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The shape checks of the head read: the file exists, no parent directory
    // between the root and it is a link (#575 item 6: a symlinked parent can
    // lead outside the repository although the lexical path is under the
    // root), the file itself is no link, reparse point or device, and it is
    // within the one-MiB budget.
    private static bool IsReadableRegularFile(FileInfo info, string repositoryRoot)
    {
        if (!info.Exists || HasLinkedParentDirectory(info, repositoryRoot) || info.LinkTarget is not null)
        {
            return false;
        }

        FileAttributes attrs = info.Attributes;
        if (attrs.HasFlag(FileAttributes.ReparsePoint) || attrs.HasFlag(FileAttributes.Device))
        {
            return false;
        }

        return info.Length <= MaxFileBytes;
    }

    // True when a directory between `repositoryRoot` (exclusive) and the
    // file (inclusive of the file's own directory) is a symlink or a reparse
    // point: such a parent can lead outside the repository although the
    // lexical path is under the root.
    private static bool HasLinkedParentDirectory(FileInfo file, string repositoryRoot)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryRoot));
        DirectoryInfo? directory = file.Directory;
        while (directory is not null && !PathHelper.PathsEqual(directory.FullName, root))
        {
            if (directory.LinkTarget is not null || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }

            directory = directory.Parent;
        }

        return false;
    }

    // The Warning sort: path (ordinal), then StartLine, StartColumn,
    // EndLine, EndColumn, rule id and message (ordinal). The order is
    // total over the fields of a finding, so two runs over the same
    // findings serialise the same JSON whatever order the findings
    // arrived in. The path comparison is ordinal: the path is a
    // ChangedLines key, already repository-relative and '/'-separated
    // (the diff parser keeps case and normalises '\\' to '/' on every
    // OS); positions compare as integers.
    internal sealed class WarningComparer : IComparer<ProfileFinding>
    {
        public static readonly WarningComparer Instance = new();

        public int Compare(ProfileFinding? x, ProfileFinding? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            int byPath = string.CompareOrdinal(x.Path, y.Path);
            if (byPath is not 0)
            {
                return byPath;
            }

            int byStartLine = x.StartLine.CompareTo(y.StartLine);
            if (byStartLine is not 0)
            {
                return byStartLine;
            }

            int byStartColumn = x.StartColumn.CompareTo(y.StartColumn);
            if (byStartColumn is not 0)
            {
                return byStartColumn;
            }

            int byEndLine = x.EndLine.CompareTo(y.EndLine);
            if (byEndLine is not 0)
            {
                return byEndLine;
            }

            int byEndColumn = x.EndColumn.CompareTo(y.EndColumn);
            if (byEndColumn is not 0)
            {
                return byEndColumn;
            }

            int byRule = string.CompareOrdinal(x.RuleId, y.RuleId);
            return byRule is not 0 ? byRule : string.CompareOrdinal(x.Message, y.Message);
        }
    }
}
