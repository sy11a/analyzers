using System.Text;
using System.Text.RegularExpressions;

namespace Sy11a.Docs.Rules;

// SYD0007, the `instructions` entries of `opencode.json` (case 0009
// R-051).
//
// opencode reads every file that an `instructions` entry matches, and it
// skips an entry that matches nothing without a word. The expressions
// below are the ones the loader reads a pattern with, and the walk of the
// instructions of the repository (`InstructionWalk`) reads a segment of a
// pattern with them (#901).
//
// The pattern is a '/'-separated path with the wildcards of a shell: a
// leading './' is dropped, '*' stands for the characters of a segment but
// its '/', '**' as a whole segment stands for zero or more segments, '?'
// stands for one character but '/', a class '[...]' stands for one of the
// characters it lists, and every other character is the character
// itself.
//
// A '{a,b,c}' group belongs to the pattern and not to a segment: the walk
// of the instructions of the repository expands it into the names it lists
// before it matches a segment of the pattern (#901), so a segment reads
// no group.
//
// The rule hands the walk the normalised pattern of an entry, and it is
// a '/'-separated path: a '\' of an entry is a separator there
// (`InstructionsRule`), so no '\' separator reaches the walk.
//
// The walk of the instructions of the repository (`InstructionWalk`, #901)
// is the only reader of these segment expressions.
//
// The comparison is ordinal, so the same pattern names the same files on
// every system.
internal static class InstructionGlob
{
    // The segment of the pattern as a regular expression: the wildcards it
    // holds and the characters themselves.
    //
    // The walk of the instructions of the repository matches the segments
    // of a pattern one by one, and it takes the expression of a segment
    // from here, so that the pattern of an entry is read the same way by
    // the walk (#901).
    //
    // The braces of a pattern are read by the `ExpandBraces` of the walk
    // before any segment is matched (#901), so a segment sees a brace only
    // as a character, an unbalanced leftover included.
    internal static string SegmentRegex(string segment)
    {
        StringBuilder regex = new();

        for (int i = 0; i < segment.Length; i++)
        {
            char c = segment[i];

            switch (c)
            {
                case '*':
                    {
                        // The characters of the segment but its '/'.
                        regex.Append("[^/]*");
                        break;
                    }

                case '?':
                    {
                        // One character of the segment but its '/'.
                        regex.Append("[^/]");
                        break;
                    }

                case '[':
                    {
                        // The class of the characters the '[' starts, or
                        // the character itself when no ']' of the segment
                        // closes it.
                        string? classRegex = ClassOf(segment, i, out int past);
                        regex.Append(classRegex ?? Regex.Escape("["));
                        i = past - 1;
                        break;
                    }

                default:
                    {
                        regex.Append(Regex.Escape(c.ToString()));
                        break;
                    }
            }
        }

        return regex.ToString();
    }

    // The class of the characters a '[' of the segment starts, as the
    // class of a regular expression between its own brackets, and the
    // place the segment goes on at; or null, and the place one character
    // behind, when no ']' of the segment closes the '[': such a bracket
    // is the character itself.
    //
    // The class stands for one of the characters it lists, as glob 13
    // reads it (npm minimatch): a '!' or a '^' first in it turns it over
    // — one character but the ones it lists — a '-' between two members
    // is the range between them ('a-z'), a ']' first in it and a '\'
    // anywhere in it are members, and a '-' at the start, at the end or
    // behind a range is one too. The class is read within the segment
    // alone, so the ']' of a later segment closes nothing.
    private static string? ClassOf(string segment, int start, out int past)
    {
        int at = start + 1;

        // A '!' or a '^' first in the class negates it.
        bool negated = at < segment.Length && segment[at] is '!' or '^';
        if (negated)
        {
            at++;
        }

        // A ']' first in the class is a member of it, so the search for
        // the ']' that closes the class starts behind it.
        int body = at;
        if (at < segment.Length && segment[at] is ']')
        {
            at++;
        }

        int close = segment.IndexOf(']', at, StringComparison.Ordinal);
        if (close < 0)
        {
            past = start + 1;
            return null;
        }

        past = close + 1;

        // The members of the class, as its body; a class that no member
        // remains in names no character, or every character behind a
        // negation.
        string? members = MembersOf(segment, body, close);
        if (members is null)
        {
            return negated ? "[\\d\\D]" : "[^\\d\\D]";
        }

        return "[" + (negated ? "^" : string.Empty) + members + "]";
    }

    // The members of the class a '[' of the segment starts, as the body
    // of the class of a regular expression — the part between its own
    // brackets — or null when no member remains in it.
    //
    // The members come one after the other. A dash between two members
    // joins them into a range, and the member behind the dash closes
    // the range, so a dash behind a range is a member. A range whose
    // end comes before its start is empty, as glob 13 reads it: it
    // takes the member before the dash with it, and a class no member
    // remains in matches no name at all.
    private static string? MembersOf(string segment, int body, int close)
    {
        StringBuilder characters = new();
        int plain = 0;
        bool ranged = false;
        for (int i = body; i < close; i++)
        {
            char c = segment[i];

            if (c is '-' && i > body && i + 1 < close && !ranged)
            {
                // The member before the dash opens the range, so the
                // empty range takes it back out of the class.
                char from = segment[i - 1];
                char to = segment[i + 1];
                if (from <= to)
                {
                    characters.Append('-');
                    AppendMember(characters, to);
                }
                else
                {
                    characters.Length = plain;
                }

                i++;
                ranged = true;
                continue;
            }

            plain = characters.Length;
            AppendMember(characters, c);
            ranged = false;
        }

        return characters.Length is 0 ? null : characters.ToString();
    }

    // One member of a class of characters, as the member of the class of
    // a regular expression: the characters that mean something in a class
    // of one are escaped, and every other character is the character
    // itself.
    private static void AppendMember(StringBuilder characters, char c)
    {
        if (c is '\\' or ']' or '-' or '^' or '[')
        {
            characters.Append('\\');
        }

        characters.Append(c);
    }
}
