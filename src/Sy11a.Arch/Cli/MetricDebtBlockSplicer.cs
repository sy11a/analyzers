using System.Runtime.InteropServices;
using System.Text;

namespace Sy11a.Arch.Cli;

// Pure text splice (case 0004 R-066 step 4). The original
// `architecture.yaml` is text; the metric_debt section is replaced in
// place and the rest of the file is byte-identical. The block is the
// `metric_debt:` line at column 0 plus every following line that is
// indented or starts with `-`. A column-0 `#` comment line that is
// directly followed by more indented block content is also part of
// the block (it gets rewritten away, which is acceptable). Blank
// lines, column-0 `#` comment lines that are not followed by block
// content, and column-0 `#` comment lines that lead the run of
// out-of-block lines all stay outside the block, so the `metric_debt:`
// block never swallows comments meant for whatever follows it. The
// flow form `metric_debt: []` lives on a single line; an empty entry
// list removes the block entirely; a missing block is appended. The
// line ending follows the original.
internal static class MetricDebtBlockSplicer
{
    // The byte span of a top-level `metric_debt:` block inside an
    // `architecture.yaml` source. `Start` is the index of the first
    // character of the `metric_debt:` line; `EndExclusive` is the
    // index one past the last character of the block (the first
    // character of the next column-0 key, or one past the end of the
    // text).
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BlockLocation(int Start, int EndExclusive);

    public static string Splice(string original, IReadOnlyList<MetricDebtDraftEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(entries);

        string lineEnding = DetectLineEnding(original);
        BlockLocation? location = FindBlock(original);

        if (entries.Count is 0)
        {
            return location is null ? original : RemoveBlock(original, location.Value);
        }

        string newBlock = RenderBlock(entries, lineEnding);

        return location is null
            ? AppendBlock(original, newBlock, lineEnding)
            : ReplaceBlock(original, location.Value, newBlock, lineEnding);
    }

    private static string DetectLineEnding(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is '\n')
            {
                return i > 0 && text[i - 1] is '\r' ? "\r\n" : "\n";
            }
        }

        return "\n";
    }

    private static BlockLocation? FindBlock(string text)
    {
        int lineStart = 0;
        while (true)
        {
            int lineEnd = text.IndexOf('\n', lineStart, StringComparison.Ordinal);
            string line = lineEnd is -1 ? text[lineStart..] : text[lineStart..lineEnd];

            if (StartsAtColumnZero(line, MetricDebtYamlFormat.BlockKey))
            {
                return new BlockLocation(lineStart, ScanBlockEnd(text, lineEnd is -1 ? text.Length : lineEnd + 1));
            }

            if (lineEnd is -1)
            {
                return null;
            }

            lineStart = lineEnd + 1;
        }
    }

    private static int ScanBlockEnd(string text, int from)
    {
        // The block extends from `from` to the position right after the
        // last line that is indented, starts with `-`, or is a column-0
        // `#` comment that is directly followed by indented/`-` content
        // (the comment is treated as part of the block because the
        // rewrite will replace it; anything else before the next
        // column-0 key, including a run of blank lines, stays outside).
        int blockEnd = from;
        int lineStart = from;
        while (lineStart < text.Length)
        {
            int nextEnd = text.IndexOf('\n', lineStart, StringComparison.Ordinal);
            int lineEnd = nextEnd is -1 ? text.Length : nextEnd;
            int nextLineStart = nextEnd is -1 ? text.Length : nextEnd + 1;

            if (lineStart < lineEnd)
            {
                char first = text[lineStart];
                if (first is ' ' or '-')
                {
                    blockEnd = nextLineStart;
                }
                else if (first is '#' && IsFollowedByBlockContent(text, nextLineStart))
                {
                    blockEnd = nextLineStart;
                }
                else if (!IsBlankRange(text, lineStart, lineEnd))
                {
                    return blockEnd;
                }
            }

            lineStart = nextLineStart;
        }

        return blockEnd;
    }

    private static bool IsFollowedByBlockContent(string text, int from)
    {
        int scan = from;
        while (scan < text.Length)
        {
            int nextEnd = text.IndexOf('\n', scan, StringComparison.Ordinal);
            int lineEnd = nextEnd is -1 ? text.Length : nextEnd;
            if (lineEnd > scan)
            {
                char first = text[scan];
                if (first is ' ' or '-')
                {
                    return true;
                }

                if (first is not '#' && !IsBlankRange(text, scan, lineEnd))
                {
                    return false;
                }
            }

            scan = nextEnd is -1 ? text.Length : nextEnd + 1;
        }

        return false;
    }

    private static bool IsBlankRange(string text, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            char c = text[i];
            if (c is not (' ' or '\t' or '\r'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsAtColumnZero(string line, string prefix)
    {
        if (line.Length < prefix.Length)
        {
            return false;
        }

        for (int i = 0; i < prefix.Length; i++)
        {
            if (line[i] != prefix[i])
            {
                return false;
            }
        }

        return true;
    }

    private static string RemoveBlock(string original, BlockLocation location)
    {
        // The block lives inside a file where everything before it and
        // after it must stay byte-identical. Blank lines and trailing
        // comments that followed the block are not part of the block,
        // so the surrounding context already has them.
        return string.Concat(original.AsSpan(0, location.Start), original.AsSpan(location.EndExclusive));
    }

    private static string AppendBlock(string original, string newBlock, string lineEnding)
    {
        StringBuilder builder = new(original.Length + newBlock.Length + 2);
        _ = builder.Append(original);
        if (original.Length is 0 || original[^1] is not '\n')
        {
            _ = builder.Append(lineEnding);
        }

        _ = builder.Append(newBlock);
        return builder.ToString();
    }

    private static string ReplaceBlock(string original, BlockLocation location, string newBlock, string lineEnding)
    {
        // `newBlock` starts with `metric_debt:` and ends with the
        // line ending of the last entry line. The character right
        // before `blockStart` is whatever the line before the block
        // ends with (almost always `\n`); if it does not, insert one
        // so the block is on its own line. The character at
        // `blockEnd` is the first character of whatever line follows
        // the block; the new block already ends with a line ending,
        // so no separator is needed there.
        string before = original[..location.Start];
        string after = original[location.EndExclusive..];
        StringBuilder builder = new(before.Length + newBlock.Length + after.Length + lineEnding.Length);
        _ = builder.Append(before);
        if (before.Length > 0 && before[^1] is not '\n')
        {
            _ = builder.Append(lineEnding);
        }

        _ = builder.Append(newBlock);
        _ = builder.Append(after);
        return builder.ToString();
    }

    private static string RenderBlock(IReadOnlyList<MetricDebtDraftEntry> entries, string lineEnding)
    {
        StringBuilder builder = new();
        MetricDebtYamlFormat.AppendBlock(builder, entries, lineEnding);
        return builder.ToString();
    }
}