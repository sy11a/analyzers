namespace Sy11a.Git.Rules;

// The git pathname glob (case 0010 R-068, R-070), written from
// gitignore(5) and `git help glob`: `*` and `?` never match a slash,
// `[...]` is one character of a set, `\` makes the next character literal,
// `**/` at the start or after a slash is zero or more directories, `/**`
// at the end is everything inside, and any other `**` is a `*`.
//
// The match is ordinal (git's default `core.ignorecase=false`) and runs
// without a regex: a table of "the parts from here match the text from
// here" fills from the end of both, so every glob ends in time linear in
// the glob times the path, whatever its stars (no backtracking, no
// timeout).
//
// Sy11a.Gate.PathGlob does not fit the generated-output rules: it knows no
// `[...]`, and it is a regex with a timeout.
internal static class Wildmatch
{
    // Whether the glob matches the whole path.
    public static bool IsMatch(string glob, string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        IReadOnlyList<WildmatchToken>? tokens = WildmatchParser.Parse(glob);
        if (tokens is null)
        {
            return false;
        }

        // `next[j]`: the parts after the current one match the text from
        // index j. Past the last part only the end of the text matches.
        bool[] next = new bool[path.Length + 1];
        next[path.Length] = true;
        for (int t = tokens.Count - 1; t >= 0; t--)
        {
            next = Row(tokens[t], path, next);
        }

        return next[0];
    }

    // The row of one part: whether this part and the ones after it match
    // the text from each index.
    private static bool[] Row(WildmatchToken token, string path, bool[] next)
    {
        return token.Kind switch
        {
            WildmatchTokenKind.Star => RunRow(path, next, crossesSlash: false),
            WildmatchTokenKind.DoubleStar => RunRow(path, next, crossesSlash: true),
            WildmatchTokenKind.DirectoryStar => DirectoryRow(path, next),
            _ => CharRow(token, path, next),
        };
    }

    // A part that takes one character: it takes the one at j, and the rest
    // matches from j + 1.
    private static bool[] CharRow(WildmatchToken token, string path, bool[] next)
    {
        bool[] row = new bool[path.Length + 1];
        for (int j = path.Length - 1; j >= 0; j--)
        {
            row[j] = next[j + 1] && token.Accepts(path[j]);
        }

        return row;
    }

    // A star: it takes nothing, or one more character (no slash unless it
    // crosses directories) and stays.
    private static bool[] RunRow(string path, bool[] next, bool crossesSlash)
    {
        bool[] row = new bool[path.Length + 1];
        row[path.Length] = next[path.Length];
        for (int j = path.Length - 1; j >= 0; j--)
        {
            row[j] = next[j] || (row[j + 1] && (crossesSlash || path[j] != '/'));
        }

        return row;
    }

    // `**/`: it takes nothing, or a run of text that ends in a slash.
    private static bool[] DirectoryRow(string path, bool[] next)
    {
        bool[] row = new bool[path.Length + 1];
        row[path.Length] = next[path.Length];
        bool slashAhead = false;
        for (int j = path.Length - 1; j >= 0; j--)
        {
            slashAhead = slashAhead || (path[j] == '/' && next[j + 1]);
            row[j] = next[j] || slashAhead;
        }

        return row;
    }
}
