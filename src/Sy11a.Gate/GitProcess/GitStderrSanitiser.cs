using System.Buffers;
using System.Globalization;
using System.Text;

namespace Sy11a.Gate.GitProcess;

// The one sanitiser of a git's own stderr on its way into a report
// (m6): the stderr of a run is the repository's text - a helper, a
// hook or a config of the checkout can put any of it there - and it
// reaches the console, a document and a report. So every character
// that could forge a line, an escape or an inline code span is
// written in its escaped form: a control character (C0, so CR, LF and
// TAB, DEL and the C1 range), a format character (a bidi override, a
// tag character), the line and paragraph separators U+2028 and
// U+2029 and the backtick become \uXXXX (\UXXXXXXXX outside the BMP),
// and a backslash is doubled, so a stderr that spells \u000A itself
// cannot pass for an escaped newline.
//
// The rule of a rune is the gate's one spelling of it,
// UntrustedText.EscapeRune (#1246 m2), the twin of the lint's
// UntrustedSpellingNote.Neutralise: the gate cannot reference the lint
// assembly, and the two spell the same rule. Keep the two in step. The cap of the escaped
// text is the gate's own: a path of the lint is short, and the stderr
// of a run is not.
//
// The text is walked by Rune, so a character outside the BMP - a tag
// character, say - is judged as the one character it is and written in
// its eight-digit form; a lone surrogate is written out as \uXXXX too.
internal static class GitStderrSanitiser
{
    // The cap of the escaped text: 4 KiB of characters. The escaped
    // text of a run's stderr is what a report carries, so it is
    // bounded there - the bytes the runner kept are bounded already,
    // but the escaped text is up to six times their number.
    internal const int EscapedCapCharacters = 4 * 1024;

    // The bytes of untrusted text the escape decodes at most
    // (EscapeUntrusted): three per character of the cap of the escaped
    // text, and a sequence's worth more.
    internal const int UntrustedByteCap = (3 * EscapedCapCharacters) + 4;

    // The bytes of a run's stderr as a report may carry them: decoded
    // as UTF-8 (a byte that is not one is a replacement, never a
    // refusal - the stderr of a run is a report, not a verdict), a
    // byte order mark dropped (it is no part of the text git wrote),
    // the ends trimmed (the newline git ends its text with is no part
    // of the report, and an escaped one would be noise), and every
    // character that could forge something escaped.
    //
    // The escaped text is capped at EscapedCapCharacters, and the cut
    // is only ever at the end of an escape or of a rune: the text of a
    // report never carries half an escape (`\u00`) and never half a
    // surrogate pair. The bytes the runner keeps are its first 64 KiB
    // (BoundedGit.StderrCapBytes), and the escaped text is longer than
    // the bytes it came from (a control character costs six
    // characters), so the cap of the text is its own and smaller.
    public static string Sanitise(ReadOnlySpan<byte> stderr)
        => Sanitise(stderr, out _);

    // The same escaped text, and whether the cap of the escaped text
    // cut it (#1246 item 1): a report that carries a cut text says so
    // (BoundedGit.GitRun.SanitisedError), whichever cap cut it - the
    // runner's cap of the bytes or this cap of the escaped text.
    public static string Sanitise(ReadOnlySpan<byte> stderr, out bool cut)
        => Escape(Masked(GitOutputText.Decode(stderr).Trim()), out cut);

    // The bound mask of the runner (BoundedGit.SanitizedMask, n4 of the
    // review over #1307) sees the decoded stderr BEFORE the escape and
    // BEFORE the cap of the escaped text: a fragment that holds a
    // backslash (DOMAIN\user) is matched before the escape doubles it,
    // and a fragment across the cap cannot leave its head behind. Null -
    // every tool but the opsec gate - keeps the text as it was, byte for
    // byte. The untrusted escape of a stdout (EscapeUntrusted) never
    // passes the mask: its callers own what they show of a git's answer.
    private static string Masked(string text)
        => BoundedGit.SanitizedMask is { } mask ? mask(text) : text;

    // The escaped text of untrusted bytes as they are, not trimmed: a
    // part of a git's stdout a failure message shows (the header of an
    // answer, BoundedGit.SanitiseUntrusted), where a leading or a
    // trailing space is part of what makes it wrong.
    //
    // The bytes are capped BEFORE they are decoded (#1246): every
    // character of the escaped text comes from at most three bytes (a
    // UTF-8 sequence of four bytes is two characters), so the first
    // UntrustedByteCap bytes always fill the cap of the escaped text,
    // and a caller that hands over more never makes the decode walk all
    // of them. A sequence the cut splits decodes as a replacement, but
    // never reaches the text: the bytes before it are at least
    // UntrustedByteCap - 6 (a byte order mark the decode strips and the
    // split tail), at most three per character, so they are at least
    // EscapedCapCharacters characters, fill the cap of the escaped text on
    // their own, and the replacement is cut.
    public static string EscapeUntrusted(ReadOnlySpan<byte> text, out bool cut)
    {
        if (text.Length <= UntrustedByteCap)
        {
            return Escape(GitOutputText.Decode(text), out cut);
        }

        string escaped = Escape(GitOutputText.Decode(text[..UntrustedByteCap]), out _);
        cut = true;
        return escaped;
    }

    // The escaped text: the backslash doubled, the backtick and every
    // control, format, line and paragraph character in their escaped
    // form, and every other character as itself.
    //
    // The text is capped: a segment that does not fit whole is not
    // written at all, so the cap cuts only at the end of an escape or
    // of a rune - never inside a `\uXXXX` and never between the two
    // halves of a surrogate pair. `cut` says whether a segment was left
    // out: the text is a part of what git wrote, not all of it.
    private static string Escape(string text, out bool cut)
    {
        StringBuilder builder = new(Math.Min(text.Length, EscapedCapCharacters));
        int index = 0;
        cut = false;
        while (index < text.Length)
        {
            int consumed = AppendNext(builder, text, index);
            if (consumed is 0)
            {
                cut = true;
                break;
            }

            index += consumed;
        }

        return builder.ToString();
    }

    // The next character of the text, escaped: the number of UTF-16
    // characters it took, or 0 when its segment did not fit the cap.
    private static int AppendNext(StringBuilder builder, string text, int index)
    {
        if (Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out int consumed) is not OperationStatus.Done)
        {
            return AppendLoneSurrogate(builder, text[index]) ? 1 : 0;
        }

        return AppendEscaped(builder, rune) ? consumed : 0;
    }

    // A lone surrogate, written out as itself: a rune that could not
    // be decoded is one character of the text, and the report carries
    // it in its escaped form.
    private static bool AppendLoneSurrogate(StringBuilder builder, char surrogate)
        => AppendSegment(builder, "\\u" + ((int)surrogate).ToString("X4", CultureInfo.InvariantCulture));

    // One rune in its escaped form: the rule is the FileTree UntrustedText's, the
    // gate's one spelling of it (the backslash doubled, the backtick and
    // every control, format, line and paragraph character escaped).
    private static bool AppendEscaped(StringBuilder builder, Rune rune)
        => AppendSegment(builder, FileTree.UntrustedText.EscapeRune(rune));

    // One segment of the escaped text, written whole or not at all: a
    // segment that does not fit inside the cap ends the text, so the
    // cap never cuts a segment in half.
    private static bool AppendSegment(StringBuilder builder, string segment)
    {
        if (builder.Length + segment.Length > EscapedCapCharacters)
        {
            return false;
        }

        _ = builder.Append(segment);
        return true;
    }
}
