using System.Globalization;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Mutation;

// The pure conversion of a `ChangedLines` map to Stryker's `--mutate`
// patterns (case 0002 M4, T42 / lab L1). A pattern is one of:
//   `**/<file path relative to the production project directory>{<from>..<to>}`
// where `<from>` is the character offset of the first character of
// `StartLine` and `<to>` is the exclusive end offset of `EndLine` (the
// offset of the line break, one past the last character). A `WholeFile`
// change is the prefix without a span. The offsets are UTF-16 character
// offsets into the text `File.ReadAllText` returns: a leading UTF-8 BOM is
// not counted (`File.ReadAllText` strips it), and `\r\n` counts as two
// characters. Stryker uses `TextSpan.FromBounds(from, to)` and keeps a
// mutant only if the span contains it, so a mutant ending on the last
// character of the line must still be inside. The text is passed in:
// `BuildPatterns` itself does no I/O; T46 tests this directly with
// synthetic texts.
internal static class MutateRanges
{
    // One file's offset pairs, one per `ChangedLineRange`, in the range
    // order. `WholeFile` is excluded: a whole-file change never asks for
    // offsets; the caller emits the prefix without a span. A range
    // whose start line is past the end of the file produces no offset
    // pair: the diff references a head line that does not exist, so
    // there is no head content to mutate (R-070: changed-lines scope;
    // an out-of-range start line is a tool-failure-free skip, not a
    // throw).
    public static IReadOnlyList<(ChangedLineRange Range, int From, int To)> ComputeOffsets(
        string text,
        IReadOnlyList<ChangedLineRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(ranges);

        if (ranges.Count is 0)
        {
            return [];
        }

        LineIndex index = LineIndex.Build(text);
        List<(ChangedLineRange Range, int From, int To)> offsets = [with(ranges.Count)];
        foreach (ChangedLineRange range in ranges)
        {
            if (range.StartLine > index.LineCount)
            {
                continue;
            }

            (int from, int to) = OffsetFor(index, range.StartLine, range.EndLine);
            offsets.Add((range, from, to));
        }

        return offsets;
    }

    private static (int From, int To) OffsetFor(LineIndex index, int startLine, int endLine)
    {
        int startIndex = startLine - 1;
        int endIndex = endLine - 1;
        if (startIndex < 0 || startIndex >= index.LineCount
            || endIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startLine),
                string.Create(CultureInfo.InvariantCulture,
                    $"ChangedLineRange {startLine}..{endLine} is outside the file (it has {index.LineCount} lines)"));
        }

        int from = index.LineStart(startIndex);
        // The exclusive end offset of `EndLine` is
        // `LineStart(EndLine) + LineLength(EndLine)`, the offset of the
        // line break that follows EndLine (one past the last char). For
        // the last line without a trailing newline, that sum equals
        // `text.Length`. A range whose end line is past the file is
        // clamped to the last line: a soft clamp, not a throw (R-070:
        // an out-of-range end line is a tool-failure-free skip; the
        // diff may reference a head line that does not exist when a
        // chunk was deleted).
        int effectiveEndIndex = endIndex >= index.LineCount ? index.LineCount - 1 : endIndex;
        int to = index.LineStart(effectiveEndIndex) + index.LineLength(effectiveEndIndex);
        return (from, to);
    }

    // The `--mutate` patterns for one file: a whole-file change gives just
    // the prefix; a partial change gives one `<prefix>{<from>..<to>}` per
    // `ChangedLineRange`. The prefix is `**/` + the path relative to the
    // production project directory. The `text` is supplied by the caller
    // so `BuildPatterns` itself does no I/O: the changed-lines and mutate-
    // patterns tests pass synthetic texts and never need the file system.
    public static IReadOnlyList<string> BuildPatterns(
        string productionProjectDirectory,
        string filePath,
        ChangedFileLines fileLines,
        string text)
    {
        ArgumentNullException.ThrowIfNull(productionProjectDirectory);
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(fileLines);
        ArgumentNullException.ThrowIfNull(text);

        string prefix = "**/" + MakeRelativePath(productionProjectDirectory, filePath);
        if (fileLines.WholeFile)
        {
            return [prefix];
        }

        if (fileLines.Ranges.Count is 0)
        {
            return [];
        }

        IReadOnlyList<(ChangedLineRange Range, int From, int To)> offsets =
            ComputeOffsets(text, fileLines.Ranges);

        List<string> patterns = [with(offsets.Count)];
        foreach ((ChangedLineRange _, int From, int To) in offsets)
        {
            patterns.Add(string.Create(CultureInfo.InvariantCulture, $"{prefix}{{{From}..{To}}}"));
        }

        return patterns;
    }

    // A file's path relative to its production project directory: both
    // inputs are forward-slash, repository-relative. A file outside the
    // production directory is a programmer error in the caller (the graph
    // guarantees containment); the empty-string prefix (a project at the
    // repository root) means the file path is already relative.
    public static string MakeRelativePath(string productionProjectDirectory, string filePath)
    {
        if (productionProjectDirectory.Length is 0)
        {
            return filePath;
        }

        string directoryWithSeparator = productionProjectDirectory + "/";
        if (!filePath.StartsWith(directoryWithSeparator, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"file '{filePath}' is not under production project directory '{productionProjectDirectory}'",
                nameof(filePath));
        }

        return filePath[directoryWithSeparator.Length..];
    }
}
