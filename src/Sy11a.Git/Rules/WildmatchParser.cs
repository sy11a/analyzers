namespace Sy11a.Git.Rules;

// The read of a git pathname glob into its parts (case 0010 R-068), as
// `git help glob` and gitignore(5) describe it: `?`, `*`, the three
// forms of `**`, `[...]` with ranges, `!` or `^` negation, a `]` first and
// the POSIX classes, and `\` that makes the next character literal.
//
// A glob git cannot read (a `[` without its `]`, an unknown class, a
// trailing `\`) matches nothing, as git's own matcher answers for it: the
// read gives no parts at all.
internal static class WildmatchParser
{
    // The members of the POSIX classes, in ASCII: git compares bytes, and
    // the names of the set are ASCII.
    private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Lower = "abcdefghijklmnopqrstuvwxyz";
    private const string Digit = "0123456789";
    private const string Punct = "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~";
    private const string Space = " \t\n\v\f\r";
    private const string Control = "\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\t\n\v\f\r\u000e\u000f\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001a\u001b\u001c\u001d\u001e\u001f\u007f";

    private static readonly Dictionary<string, string> _namedClasses = new(StringComparer.Ordinal)
    {
        ["alpha"] = Upper + Lower,
        ["alnum"] = Upper + Lower + Digit,
        ["blank"] = " \t",
        ["cntrl"] = Control,
        ["digit"] = Digit,
        ["graph"] = Upper + Lower + Digit + Punct,
        ["lower"] = Lower,
        ["print"] = Upper + Lower + Digit + Punct + " ",
        ["punct"] = Punct,
        ["space"] = Space,
        ["upper"] = Upper,
        ["xdigit"] = Digit + "ABCDEFabcdef",
    };

    // The parts of the glob, or null when git cannot read it.
    public static IReadOnlyList<WildmatchToken>? Parse(string glob)
    {
        ArgumentNullException.ThrowIfNull(glob);

        List<WildmatchToken> tokens = [];
        int i = 0;
        while (i < glob.Length)
        {
            i = ReadToken(glob, i, tokens);
            if (i < 0)
            {
                return null;
            }
        }

        return tokens;
    }

    // One part at the index: the index after it, or -1 when it does not read.
    private static int ReadToken(string glob, int i, List<WildmatchToken> tokens)
    {
        return glob[i] switch
        {
            '*' => ReadStars(glob, i, tokens),
            '[' => ReadClass(glob, i + 1, tokens),
            '\\' => ReadEscape(glob, i, tokens),
            _ => Add(tokens, glob[i] is '?' ? WildmatchToken.AnyChar : WildmatchToken.Of(glob[i]), i + 1),
        };
    }

    // Adds a part that takes one character, and gives the index after it.
    private static int Add(List<WildmatchToken> tokens, WildmatchToken token, int next)
    {
        tokens.Add(token);
        return next;
    }

    // A run of stars. Two or more that stand between slashes (or the start
    // and the end of the glob) span directories: at the end they take
    // everything, before a slash they take zero or more whole directories
    // and the slash with them. Any other run is one star.
    private static int ReadStars(string glob, int i, List<WildmatchToken> tokens)
    {
        int end = i;
        while (end < glob.Length && glob[end] is '*')
        {
            end++;
        }

        bool bounded = end - i >= 2
            && (i is 0 || glob[i - 1] is '/')
            && (end == glob.Length || glob[end] is '/');
        if (!bounded)
        {
            tokens.Add(WildmatchToken.Star);
            return end;
        }

        if (end == glob.Length)
        {
            tokens.Add(WildmatchToken.DoubleStar);
            return end;
        }

        tokens.Add(WildmatchToken.DirectoryStar);
        return end + 1;
    }

    // `\x`: the character x as it stands. A `\` at the end escapes nothing.
    private static int ReadEscape(string glob, int i, List<WildmatchToken> tokens)
    {
        if (i + 1 >= glob.Length)
        {
            return -1;
        }

        tokens.Add(WildmatchToken.Of(glob[i + 1]));
        return i + 2;
    }

    // `[...]` from the index after the `[`. A `]` right after the `[` (or
    // after its `!` or `^`) is a member, not the end of the class.
    private static int ReadClass(string glob, int start, List<WildmatchToken> tokens)
    {
        bool negated = start < glob.Length && glob[start] is '!' or '^';
        int first = negated ? start + 1 : start;
        List<(char Low, char High)> ranges = [];
        int i = first;
        while (InClass(glob, i, first))
        {
            i = ReadClassItem(glob, i, ranges);
        }

        if (i < 0 || i >= glob.Length)
        {
            return -1;
        }

        tokens.Add(new WildmatchToken(WildmatchTokenKind.Class, '\0', new WildmatchClass(negated, ranges)));
        return i + 1;
    }

    // Whether the index is still inside the class: a member read, the
    // glob not over, and no closing `]` (the first member may be one).
    private static bool InClass(string glob, int i, int first) => i >= 0 && i < glob.Length && (glob[i] is not ']' || i == first);

    // One member of a class: a POSIX class, a range `a-z` or one character.
    private static int ReadClassItem(string glob, int i, List<(char Low, char High)> ranges)
    {
        if (glob[i] == '[' && i + 1 < glob.Length && glob[i + 1] == ':')
        {
            int close = glob.IndexOf(":]", i + 2, StringComparison.Ordinal);
            if (close >= 0)
            {
                return ReadNamedClass(glob[(i + 2)..close], close + 2, ranges);
            }
        }

        int next = ReadClassChar(glob, i, out char low);
        if (next < 0)
        {
            return -1;
        }

        if (next + 1 < glob.Length && glob[next] == '-' && glob[next + 1] != ']')
        {
            int after = ReadClassChar(glob, next + 1, out char high);
            ranges.Add((low, high));
            return after;
        }

        ranges.Add((low, low));
        return next;
    }

    // `[:name:]`: the members of the named class, or -1 for a name git
    // does not know.
    private static int ReadNamedClass(string name, int next, List<(char Low, char High)> ranges)
    {
        if (!_namedClasses.TryGetValue(name, out string? members))
        {
            return -1;
        }

        foreach (char member in members)
        {
            ranges.Add((member, member));
        }

        return next;
    }

    // One character of a class, `\` escaping the next one.
    private static int ReadClassChar(string glob, int i, out char c)
    {
        if (glob[i] != '\\')
        {
            c = glob[i];
            return i + 1;
        }

        if (i + 1 >= glob.Length)
        {
            c = '\0';
            return -1;
        }

        c = glob[i + 1];
        return i + 2;
    }
}
