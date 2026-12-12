namespace Sy11a.Git.Rules;

// One line of a `.gitignore` file, as gitignore(5) reads it (case 0010
// R-068): the directory of its file, the glob, whether a leading `!`
// negates it, whether a trailing `/` keeps it to directories, and whether
// a slash at the start or in the middle anchors it at its directory.
//
// An unanchored glob matches the last part of a path at any depth under
// the directory of its file; an anchored one matches the path relative to
// that directory.
internal sealed record GitIgnorePattern(string BaseDirectory, string Glob, bool Negated, bool DirectoryOnly, bool Anchored)
{
    // The patterns of one `.gitignore` text, in file order. A leading byte
    // order mark is skipped and a CRLF line end reads as LF; a blank line
    // and a line that starts with `#` give no pattern (`\#` is a literal
    // `#`, `\!` a literal `!`: the glob keeps the escape). Trailing spaces
    // are trimmed unless a `\` escapes them.
    public static IReadOnlyList<GitIgnorePattern> Parse(string baseDirectory, string text)
    {
        ArgumentNullException.ThrowIfNull(baseDirectory);
        ArgumentNullException.ThrowIfNull(text);

        string body = text.StartsWith('\uFEFF', StringComparison.Ordinal) ? text[1..] : text;
        List<GitIgnorePattern> patterns = [];
        foreach (string raw in body.Split('\n'))
        {
            GitIgnorePattern? pattern = ParseLine(baseDirectory, raw);
            if (pattern is not null)
            {
                patterns.Add(pattern);
            }
        }

        return patterns;
    }

    // The pattern of one line, or null for a line that holds none.
    private static GitIgnorePattern? ParseLine(string baseDirectory, string raw)
    {
        string line = raw.EndsWith('\r', StringComparison.Ordinal) ? raw[..^1] : raw;
        if (line.StartsWith('#', StringComparison.Ordinal))
        {
            return null;
        }

        line = TrimTrailingSpaces(line);
        bool negated = line.StartsWith('!', StringComparison.Ordinal);
        if (negated)
        {
            line = line[1..];
        }

        bool directoryOnly = line.EndsWith('/', StringComparison.Ordinal);
        if (directoryOnly)
        {
            line = line[..^1];
        }

        bool anchored = line.Contains('/', StringComparison.Ordinal);
        if (line.StartsWith('/', StringComparison.Ordinal))
        {
            line = line[1..];
        }

        return line.Length is 0 ? null : new GitIgnorePattern(baseDirectory, line, negated, directoryOnly, anchored);
    }

    // The line without its trailing spaces: a space a `\` escapes stays,
    // with its `\`, so the glob reads it as a literal space.
    private static string TrimTrailingSpaces(string line)
    {
        int keep = 0;
        int i = 0;
        while (i < line.Length)
        {
            int width = line[i] == '\\' && i + 1 < line.Length ? 2 : 1;
            if (line[i] != ' ')
            {
                keep = i + width;
            }

            i += width;
        }

        return line[..keep];
    }
}
