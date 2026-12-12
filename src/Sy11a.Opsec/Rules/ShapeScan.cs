using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Sy11a.Opsec.Rules;

// The text walk the two shape rules share (case 0013 R-021 to R-024): the lines of a
// scanned text - numbered from 1, split on '\n', a trailing '\r' trimmed, the same read
// as the list rule's (R-012) - and the candidate matches of a shape's pattern with the
// word context the spec bounds every quantifier with. The secret walk's leading bound
// is a consumed boundary in the pattern (BoundedMatches below) and its trailing bound,
// like the whole of the engagement walk, is code - not a lookbehind, which
// NonBacktracking refuses at construction (a NotSupportedException the loader would
// refuse the file for) - the same reading the lint gate's gate-token matcher makes
// (BuildFileXmlScanner.GateTokenHits) - and because the engagement rule classifies its
// candidates on the line around them anyway (R-022).
internal static class ShapeScan
{
    // The lines of a text file, numbered from 1. The validation sits in the public face
    // and the walk in the iterator behind it, so a null text is refused before the first
    // line is pulled.
    public static IEnumerable<(int Number, string Text)> Lines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WalkLines(text);
    }

    // The secret-shape hits of one line (SYO0002, R-021): every match of every shape that
    // stands as its own token, with the 1-based column of its first character.
    public static IEnumerable<(OpsecShape Shape, int Column)> SecretHits(string line, IReadOnlyList<OpsecShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(shapes);
        return WalkSecretHits(line, shapes);
    }

    // The secret-shape hits of one text as the spans they cover (SYO0002, R-021): every
    // match of every shape that stands as its own token. The rule's finding columns and
    // the mask of a shown path (ProtectedText, R-013) read the one walk.
    public static IEnumerable<(OpsecShape Shape, int Index, int Length)> SecretSpans(string text, IReadOnlyList<OpsecShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(shapes);
        return WalkSecretSpans(text, shapes);
    }

    // The raw candidate matches of one line (SYO0003, R-022): the classification - public
    // against reserved, honest against leading zeros, its own token against a longer run -
    // is the rule's, on the line around the candidate.
    public static IEnumerable<(OpsecShape Shape, int Index, int Length)> Candidates(string line, IReadOnlyList<OpsecShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(shapes);
        return WalkCandidates(line, shapes);
    }

    private static IEnumerable<(int Number, string Text)> WalkLines(string text)
    {
        int number = 0;
        foreach (string raw in text.Split('\n'))
        {
            number++;
            yield return (number, raw.Length > 0 && raw[^1] is '\r' ? raw[..^1] : raw);
        }
    }

    private static IEnumerable<(OpsecShape Shape, int Column)> WalkSecretHits(string line, IReadOnlyList<OpsecShape> shapes)
        => WalkSecretSpans(line, shapes).Select(static span => (span.Shape, span.Index + 1));

    private static IEnumerable<(OpsecShape Shape, int Index, int Length)> WalkSecretSpans(string text, IReadOnlyList<OpsecShape> shapes)
    {
        foreach (OpsecShape shape in shapes)
        {
            foreach ((int index, int length) in BoundedMatches(shape, text))
            {
                yield return (shape, index, length);
            }
        }
    }

    private static IEnumerable<(OpsecShape Shape, int Index, int Length)> WalkCandidates(string line, IReadOnlyList<OpsecShape> shapes)
    {
        foreach (OpsecShape shape in shapes)
        {
            int start = 0;
            while (start <= line.Length)
            {
                Match match = shape.Pattern.Match(line, start);
                if (!match.Success)
                {
                    break;
                }

                // A pattern that can match nothing would loop forever; the loader's
                // shapes cannot, and the guard keeps that true whatever a hand edit
                // ships.
                if (match.Length is 0)
                {
                    start = match.Index + 1;
                    continue;
                }

                yield return (shape, match.Index, match.Length);
                start = match.Index + match.Length;
            }
        }
    }

    // The matches of one shape's pattern with the quantifier's word context bounded
    // (R-021, amended 2026-11-17). The leading bound - no word character may sit before
    // a match that starts with one itself ("xghp_...", and "task-sk-..." for the one
    // shape whose rule file joins a hyphen to the word before it; every other shape
    // keeps a hyphen a boundary, "x -ghp_...") - is consumed by the pattern the walk
    // matches with (<see cref="LeftBounded"/>); the trailing one is judged here: a match
    // a token character of the shape's own body class sits after, when it ends with a
    // word character itself, runs longer than the shape ("ghp_" plus 37 alphanumerics),
    // while a character outside that class behind the match ("AKIA..." + "-backup",
    // "ghp_..." + "_old": neither body holds the hyphen or the underscore) is a new
    // word, not the token run on. A rejected match resumes at
    // its end, and an accepted one starts the next search behind its own boundary, so
    // each position of the line is read once: a megabyte of "xsk-" units is matched
    // never and read once, not matched and rejected at every position. The resume holds
    // because the leading boundary cannot sit inside a match that runs on word
    // characters alone - every secret body but the google key's and the slack token's,
    // and a PEM header is never rejected at all, for it ends with '-', which nothing
    // fuses with - or on word and hyphen characters, the most a shape whose bound
    // refuses the hyphen can carry; the two hyphen-carrying bodies can sit a candidate
    // of their own shape only behind one of their own hyphens, inside an overlap whose
    // outermost match the walk has already judged: a slack candidate there runs the same
    // greedy segment chain to the same end and shares that verdict, and a google window
    // behind one reaches past the outer match's end, into the token run that rejected
    // it.
    private static IEnumerable<(int Index, int Length)> BoundedMatches(OpsecShape shape, string line)
    {
        Regex leftBounded = LeftBounded(shape);
        Func<char, bool> bodyClass = BodyClass(shape);
        int start = 0;
        while (start <= line.Length)
        {
            Match match = leftBounded.Match(line, start);
            if (!match.Success)
            {
                yield break;
            }

            // The shape's own match is the captured group behind the boundary the pattern
            // consumed: nothing when the empty start-of-line alternative served, one
            // boundary character anywhere else - the first column included, where the
            // boundary is the line's own first character and not the empty start
            // ("-ghp_..." is a hit at 1:2, R-021: the hyphen is a boundary).
            Group own = match.Groups[1];
            int index = own.Index;
            int length = own.Length;
            if (length is 0)
            {
                // A pattern that can match nothing would loop forever on the same
                // boundary; the loader's shapes cannot, and the guard keeps that true
                // whatever a hand edit ships.
                start = match.Index + 1;
                continue;
            }

            if (!EndBounded(bodyClass, line, index + length, line[index + length - 1]))
            {
                start = index + length;
                continue;
            }

            yield return (index, length);
            start = index + length;
        }
    }

    // A shape's pattern with the leading word boundary in front of it: the start of the
    // line, or one character outside the code's own token set (the ASCII letters, digits,
    // underscore and hyphen of <see cref="IsRun"/> - the pattern's \w is wider),
    // consumed before the pattern itself, which the wrap captures as its first group so
    // the walk reads the shape's own span off the match however much of the line the
    // boundary ate. Which characters set that bound is the shape's own data, not a rule
    // id in code (R-021, amended 2026-11-17): a shape the rule file flags
    // `hyphenJoinsWord` - the sk shape alone - takes the hyphen-joined class that
    // refuses the hyphen with the word characters, so a hyphen directly before a match
    // is part of the word ("task-sk-..." no hit); every other secret shape keeps the
    // plain class of the word characters, so a hyphen before a match stays a boundary
    // ("x -ghp_<36>" a hit). In the pattern, not a lookbehind - NonBacktracking refuses
    // lookarounds at construction - and not in code either: with the boundary consumed,
    // the engine finds a match only behind a boundary character, and the candidates a
    // hostile line glues into one long word run are skipped by the scan itself instead
    // of being matched, rejected and rescanned one position at a time. The wrapped
    // pattern is cached per shape, not per Regex: the class in front of it is the
    // shape's flag's as much as its pattern's, and a pattern alone no longer says which
    // one sits there.
    private static readonly ConditionalWeakTable<OpsecShape, Regex> _leftBounded = [];

    private static Regex LeftBounded(OpsecShape shape)
    {
        return _leftBounded.GetValue(
            shape,
            static shape => new Regex(
                "(?:\\A|" + (shape.HyphenJoinsWord ? "[^0-9A-Za-z_-]" : "[^0-9A-Za-z_]") + ")(" + shape.Pattern + ")",
                RegexOptions.NonBacktracking | RegexOptions.CultureInvariant));
    }

    // The token characters of one shape's own body class, cached per shape like the
    // wrapped pattern: the characters of the pattern's last character class - the class
    // the body's final repetition runs on ("[A-Za-z0-9]" of the classic GitHub token) -
    // probed over the token characters once, so the scan asks a table and not the
    // engine. A pattern that holds no character class (the PEM header, whose matches
    // end on a non-word character and never fuse) keeps the whole token run. Like the
    // leading bound, the class is the shape's own data, read off its pattern and not
    // named by a rule id in code, so a hand edit that changes a body changes its bound
    // with it. No match timeout: the probe is 64 single characters against a class.
    private static readonly ConditionalWeakTable<OpsecShape, Func<char, bool>> _bodyClass = [];

    private static Func<char, bool> BodyClass(OpsecShape shape)
    {
        return _bodyClass.GetValue(
            shape,
            static shape =>
            {
                string? source = LastClass(shape.Pattern.ToString());
                if (source is null)
                {
                    return static c => IsRun(c);
                }

                Regex body = new(source, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
                bool[] run = new bool[128];
                for (int c = 0; c < 128; c++)
                {
                    run[c] = IsRun((char)c) && body.IsMatch(char.ToString((char)c));
                }

                return c => c < 128 && run[c];
            });
    }

    // The last character class of a pattern, as its own text, or null when the pattern
    // holds none: the class nearest the end is the one the body's tail runs on in every
    // shipped shape ("..._[A-Za-z0-9]{36}"). Escaped brackets are literals, not
    // classes; a bracket inside a class is a literal of it, and the token run the
    // answer serves never turns on it.
    private static string? LastClass(string pattern)
    {
        for (int close = pattern.Length - 1; close >= 0; close--)
        {
            if (pattern[close] is not ']' || Escaped(pattern, close))
            {
                continue;
            }

            for (int open = close - 1; open >= 0; open--)
            {
                if (pattern[open] is '[' && !Escaped(pattern, open))
                {
                    return pattern[open..(close + 1)];
                }
            }
        }

        return null;
    }

    // Whether the bracket at a position is escaped: an odd run of backslashes sits
    // directly before it.
    private static bool Escaped(string pattern, int at)
    {
        int slashes = 0;
        for (int before = at - 1; before >= 0 && pattern[before] is '\\'; before--)
        {
            slashes++;
        }

        return slashes % 2 is 1;
    }

    // Whether nothing fuses with the match's last character: a token character of the
    // shape's own body class directly after, when that last character is a word
    // character itself, runs the match longer than the shape ("ghp_" plus 37
    // alphanumerics); a character outside the class is a new word, not the body run on.
    // A PEM header needs no end bound of its own - it ends with '-', which is no word
    // character, so the key body glued behind it on a one-line key
    // ("-----BEGIN PRIVATE KEY-----MIIB...") fuses with nothing.
    private static bool EndBounded(Func<char, bool> bodyClass, string line, int end, char last)
        => end >= line.Length || !bodyClass(line[end]) || !IsWord(last);

    // The word characters of a regex's \w (ASCII letters, digits, underscore).
    private static bool IsWord(char c)
        => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_';

    // The characters a secret token runs on: the word characters and the hyphen.
    private static bool IsRun(char c)
        => IsWord(c) || c is '-';
}
