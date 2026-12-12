using System.Globalization;
using System.Text;

namespace Sy11a.Gate;

/// <summary>
/// The text a report may quote from a repository (a path, a symlink target,
/// a line of a file): the text must stay one line, carry no terminal or bidi
/// control, and <see cref="Of"/> keeps it short. The Markdown helpers
/// (<see cref="Markdown"/>, <see cref="MarkdownBlockLine"/>,
/// <see cref="AppendMarkdownLines"/> and <see cref="AppendMarkdownBlock"/>)
/// write the text as a Markdown reader reads it: the inline markup
/// characters are escaped, and the character that starts a block is escaped
/// too, so the text cannot pose as a heading, a list, a thematic break or a
/// code block of the report.
/// </summary>
public static class ShownText
{
    private const int Limit = 200;

    /// <summary>
    /// The text as a report may show it: every character that could break the
    /// line or hide it becomes <c>?</c>, and the length does not change. A
    /// control character, a format character (the bidi controls), a line
    /// separator, a paragraph separator and a surrogate that is not half of a
    /// pair become <c>?</c>; a high surrogate followed by a low surrogate, and
    /// the low surrogate that follows it, are kept as they are only when their
    /// code point passes the same category rule as a single character.
    /// </summary>
    /// <param name="text">The text to clean.</param>
    /// <returns>The cleaned text; the result is as long as <paramref name="text"/>.</returns>
    public static string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return string.Create(text.Length, text, static (span, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                span[i] = IsSafeToShow(source, i) ? source[i] : '?';
            }
        });
    }

    /// <summary>
    /// The text as a message may quote it when the words are the
    /// repository's own - a project path, a task name, an assembly
    /// location, an exception message, a recorded value (#1246): every
    /// character that could forge a line, an escape or an inline code
    /// span is written in its escaped form (a control character, a format
    /// character and the backtick as <c>\uXXXX</c>, a backslash doubled),
    /// so the repository under test can neither end the line, reorder the
    /// text nor close a code span of the report. This is the one
    /// neutraliser - the escape rule is the FileTree
    /// <see cref="FileTree.UntrustedText"/>'s, and the lint's
    /// UntrustedSpellingNote forwards here - and the build logger, which
    /// the architecture holds to this layer, reaches it through this
    /// face.
    /// </summary>
    /// <param name="text">The text to neutralise.</param>
    /// <returns>The neutralised text; no cap and no cut marker.</returns>
    public static string Neutralise(string text) => FileTree.UntrustedText.Neutralise(text);

    /// <summary>
    /// The text as a report may show it, cut short: at most 200 characters are
    /// kept and a surrogate pair is never split - when the character at the
    /// limit is a high surrogate, it is dropped instead - and the kept text is
    /// then cleaned by <see cref="Clean"/>.
    /// </summary>
    /// <param name="text">The text to shorten.</param>
    /// <returns>The cleaned text, at most 200 characters long.</returns>
    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        int length = Math.Min(text.Length, Limit);
        if (length is Limit && char.IsHighSurrogate(text[Limit - 1]))
        {
            length--;
        }

        return Clean(text[..length]);
    }

    /// <summary>
    /// The text as a Markdown reader reads it: the text is cleaned by
    /// <see cref="Clean"/> and a backslash is put before every inline markup
    /// character, so the reader shows the text and not the markup. The
    /// trailing spaces are dropped, because two of them are a hard line
    /// break. A line that starts a block - a heading, a list, a thematic
    /// break or an indented code block - needs
    /// <see cref="MarkdownBlockLine"/>.
    /// </summary>
    /// <param name="text">The text to escape.</param>
    /// <returns>The escaped text; a Markdown reader shows the cleaned text.</returns>
    public static string Markdown(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string cleaned = Clean(text);
        int end = cleaned.Length;
        while (end > 0 && cleaned[end - 1] is ' ')
        {
            end--;
        }

        StringBuilder sb = new(cleaned.Length);
        for (int i = 0; i < end; i++)
        {
            char c = cleaned[i];
            if (IsMarkdownMarkup(c))
            {
                _ = sb.Append('\\');
            }

            _ = sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>
    /// The text as a Markdown reader reads it when the text starts a block:
    /// the text is escaped with <see cref="Markdown"/>, its leading spaces
    /// are dropped - four of them would open an indented code block - and
    /// the character that starts the block gets a backslash before it, so
    /// the text cannot pose as a heading, a list, a thematic break or a
    /// table row.
    /// </summary>
    /// <param name="text">The text to escape.</param>
    /// <returns>The escaped text; a Markdown reader shows the cleaned text.</returns>
    public static string MarkdownBlockLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return BlockLine(Markdown(text));
    }

    /// <summary>
    /// The text as a Markdown code span that shows the text exactly: the text
    /// is cleaned by <see cref="Clean"/> and put between backtick fences. The
    /// fence is one backtick longer than the longest run of backticks in the
    /// text, so the text cannot close the span; one space is put on each side
    /// when the text starts or ends with a backtick or a space and is not all
    /// spaces, because Markdown strips one space on each side then.
    /// </summary>
    /// <param name="text">The text to put in a code span.</param>
    /// <returns>The code span; an empty text gives an empty string.</returns>
    public static string CodeSpan(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string cleaned = Clean(text);
        if (cleaned.Length is 0)
        {
            return string.Empty;
        }

        string fence = new('`', LongestBacktickRun(cleaned) + 1);
        if (!NeedsPadding(cleaned))
        {
            return fence + cleaned + fence;
        }

        return fence + " " + cleaned + " " + fence;
    }

    /// <summary>
    /// Appends the text to the builder line by line: the lines are cleaned
    /// one by one with <see cref="Clean"/>, a trailing <c>\r</c> is dropped
    /// and a final empty piece is dropped. Every line but the first is
    /// indented by four spaces, so it cannot start at column 0 and pose as a
    /// report line of its own; the first line continues what the caller has
    /// already written, so a caller that writes nothing first gets the first
    /// line at column 0. Every line ends with a newline.
    /// </summary>
    /// <param name="sb">The builder the lines are appended to.</param>
    /// <param name="text">The text to append, line by line.</param>
    public static void AppendLines(StringBuilder sb, string text)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(text);

        _ = AppendTransformed(sb, text, static (line, _) => Clean(line));
    }

    /// <summary>
    /// Appends the text to the builder line by line, as Markdown: the lines
    /// are escaped one by one with <see cref="Markdown"/>, a trailing
    /// <c>\r</c> is dropped and a final empty piece is dropped. A line that
    /// is empty after the escaping - an empty line, or a line of spaces
    /// only - is not written at all: a blank line would end the paragraph,
    /// and the line after it, with its four spaces, would open an indented
    /// code block. Every line but the first is indented by four spaces, so
    /// it cannot start at column 0 and pose as a report line of its own; a
    /// line whose first character after its leading spaces is <c>#</c>,
    /// <c>-</c>, <c>+</c>, <c>=</c> or <c>:</c> gets a backslash before that
    /// character - a table delimiter row starts with a colon - and a line
    /// that starts an ordered list (digits followed by <c>.</c> or <c>)</c>)
    /// gets a backslash before the <c>.</c> or <c>)</c>, because an indented
    /// line inside a list item would otherwise start a heading or a list.
    /// The first line continues what the caller has already written, and
    /// it is always written, even when it is empty: it ends the line the
    /// caller has started. When the caller has written nothing on the
    /// line - the builder is empty or ends with a newline - the text is
    /// written as <see cref="AppendMarkdownBlock"/> writes it, so its first
    /// line cannot start a heading or a list. Every line ends with a
    /// newline.
    /// </summary>
    /// <param name="sb">The builder the lines are appended to.</param>
    /// <param name="text">The text to append, line by line.</param>
    public static void AppendMarkdownLines(StringBuilder sb, string text)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(text);

        if (AtLineStart(sb))
        {
            AppendMarkdownBlock(sb, text);
            return;
        }

        _ = AppendTransformed(sb, text, static (line, first) => MarkdownLines(line, first));
    }

    /// <summary>
    /// Appends the text to the builder line by line, as the start of a
    /// Markdown block: a line that is empty after the escaping - an empty
    /// line, or a line of spaces only - is not written at all: a blank line
    /// would end the paragraph, and the line after it, with its four spaces,
    /// would open an indented code block. The first line that is written
    /// starts the block: it is escaped with
    /// <see cref="MarkdownBlockLine"/>, so it cannot pose as a heading, a
    /// list or a thematic break, and the other lines are escaped like the
    /// lines of <see cref="AppendMarkdownLines"/>. A trailing <c>\r</c> is
    /// dropped and a final empty piece is dropped. Every line but the first
    /// one that is written is indented by four spaces, so it cannot start
    /// at column 0 and pose as a report line of its own. Every line ends
    /// with a newline. A text whose lines are all empty writes the line
    /// <c>(empty)</c>: a line the caller has started is closed and is never
    /// an empty list item, which CommonMark would read as a setext
    /// underline under the paragraph above, and a block at the start of a
    /// line is never left out.
    /// </summary>
    /// <param name="sb">The builder the lines are appended to.</param>
    /// <param name="text">The text to append, line by line.</param>
    public static void AppendMarkdownBlock(StringBuilder sb, string text)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(text);

        if (AppendTransformed(sb, text, static (line, first) => MarkdownBlockLines(line, first)))
        {
            return;
        }

        _ = sb.AppendLine("(empty)");
    }

    // A surrogate is a character only when it is half of a pair: a lone high
    // or low surrogate has no glyph of its own, so it is shown as `?` like a
    // control character. A valid pair is kept only when its whole code point
    // passes the same category rule as a single character. The neighbour is
    // read from the source and not from the written span, because the span
    // already holds `?` where the source held the character that was replaced.
    private static bool IsSafeToShow(string source, int index)
    {
        char c = source[index];
        if (char.IsHighSurrogate(c))
        {
            if (index + 1 >= source.Length || !char.IsLowSurrogate(source[index + 1]))
            {
                return false;
            }

            int codePoint = char.ConvertToUtf32(c, source[index + 1]);
            return !IsUnsafeCategory(CharUnicodeInfo.GetUnicodeCategory(codePoint));
        }

        if (char.IsLowSurrogate(c))
        {
            if (index is 0 || !char.IsHighSurrogate(source[index - 1]))
            {
                return false;
            }

            int codePoint = char.ConvertToUtf32(source[index - 1], c);
            return !IsUnsafeCategory(CharUnicodeInfo.GetUnicodeCategory(codePoint));
        }

        return !IsUnsafeCategory(CharUnicodeInfo.GetUnicodeCategory(c));
    }

    private static bool IsUnsafeCategory(UnicodeCategory category)
    {
        return category is UnicodeCategory.Control
            or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator;
    }

    // The characters a Markdown reader takes for markup: a backslash before
    // each of them keeps the reader from reading them as markup.
    private static bool IsMarkdownMarkup(char c)
        => c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '!' or '&' or '|' or '~';

    // The longest run of backticks in the text: the fence of a code span is
    // one backtick longer, so the text cannot close the span.
    private static int LongestBacktickRun(string text)
    {
        int longest = 0;
        int run = 0;
        foreach (char c in text)
        {
            if (c is '`')
            {
                run++;
                if (run > longest)
                {
                    longest = run;
                }
            }
            else
            {
                run = 0;
            }
        }

        return longest;
    }

    // A code span loses one space on each side when its content starts and
    // ends with a space, so the content is padded with a space when it starts
    // or ends with a backtick or a space. A text that is all spaces is not
    // padded: Markdown keeps it as it is, spaces and all.
    private static bool NeedsPadding(string text)
    {
        if (IsAllSpaces(text))
        {
            return false;
        }

        char first = text[0];
        char last = text[^1];
        bool firstIsEdge = first is '`' or ' ';
        bool lastIsEdge = last is '`' or ' ';
        return firstIsEdge || lastIsEdge;
    }

    private static bool IsAllSpaces(string text)
    {
        foreach (char c in text)
        {
            if (c is not ' ')
            {
                return false;
            }
        }

        return true;
    }

    // The builder is at the start of a line when it is empty or when its
    // last character is a newline: nothing has been written on the line
    // yet, so a text that is appended now starts the line.
    private static bool AtLineStart(StringBuilder sb)
        => sb.Length is 0 || sb[^1] is '\n';

    // The line as `AppendMarkdownLines` shows it: a line that is empty
    // after the escaping is not written at all - a blank line would end the
    // paragraph, and the line after it, with its four spaces, would open an
    // indented code block. The first line that is written continues what
    // the caller has already written, so it is written as it is, even when
    // it is empty; the other lines get a backslash before the character
    // that starts a block, because an indented line inside a list item
    // would otherwise start a heading or a list.
    private static string? MarkdownLines(string line, bool first)
    {
        string escaped = Markdown(line);
        if (first)
        {
            return escaped;
        }

        return escaped.Length is 0 ? null : EscapeBlockStart(escaped);
    }

    // The line as `AppendMarkdownBlock` shows it: a line that is empty
    // after the escaping is not written at all - a blank line would end the
    // paragraph, and the line after it, with its four spaces, would open an
    // indented code block. The first line that is written starts the block,
    // so its leading spaces go and its block starter gets a backslash; the
    // other lines continue the block and keep their leading spaces. When no
    // line is written at all, the block writes the line `(empty)` of its own,
    // so the line the caller started is closed and is never an empty list
    // item, which CommonMark would read as a setext underline under the
    // paragraph above.
    private static string? MarkdownBlockLines(string line, bool first)
    {
        string escaped = Markdown(line);
        if (escaped.Length is 0)
        {
            return null;
        }

        return first ? BlockLine(escaped) : EscapeBlockStart(escaped);
    }

    // The escaped line as the first line of a Markdown block: its leading
    // spaces go - four of them would open an indented code block - and the
    // character that starts the block gets a backslash before it.
    private static string BlockLine(string escaped)
        => EscapeBlockStart(escaped.TrimStart(' '));

    // The escaped line with a backslash right before the character that
    // starts a block: a '#', '-', '+', '=' or ':' after the leading spaces,
    // or the '.' or ')' that ends the digits of an ordered list. None of
    // these characters is escaped by `Markdown`, so the positions are the
    // same in the escaped line. The backslash goes right before that
    // character, so the leading spaces stay.
    private static string EscapeBlockStart(string escaped)
    {
        int start = FirstNonSpace(escaped);
        if (start == escaped.Length)
        {
            return escaped;
        }

        char c = escaped[start];
        if (c is '#' or '-' or '+' or '=' or ':')
        {
            return WithBackslash(escaped, start);
        }

        int marker = start;
        while (marker < escaped.Length && char.IsAsciiDigit(escaped[marker]))
        {
            marker++;
        }

        if (marker > start && marker < escaped.Length && escaped[marker] is '.' or ')')
        {
            return WithBackslash(escaped, marker);
        }

        return escaped;
    }

    // The first character of the text that is not a space: the character that
    // starts the block, when the text has a leading space at all.
    private static int FirstNonSpace(string text)
    {
        int index = 0;
        while (index < text.Length && text[index] is ' ')
        {
            index++;
        }

        return index;
    }

    // The text with a backslash right before the character at the index: the
    // reader shows the character as text and not as markup.
    private static string WithBackslash(string text, int index)
        => text.Insert(index, "\\");

    // The loop of `AppendLines`, `AppendMarkdownLines` and
    // `AppendMarkdownBlock`: the text is split into lines, a trailing '\r'
    // is dropped from every line and a final empty piece is dropped; every
    // line but the first one that is written is indented by four spaces and
    // every line ends with a newline. The transform turns a line into the
    // text that is written; it gives null for a line that is not written at
    // all - a blank line would end the paragraph, and the line after it,
    // with its four spaces, would open an indented code block - and it tells
    // whether the line is the first one that is written. The loop tells
    // whether it wrote a line at all, so the caller can close the line it
    // has started when the text held none.
    private static bool AppendTransformed(StringBuilder sb, string text, Func<string, bool, string?> transform)
    {
        string[] pieces = text.Split('\n');
        int count = text.Length > 0 && text[^1] is '\n' ? pieces.Length - 1 : pieces.Length;
        bool written = false;
        for (int i = 0; i < count; i++)
        {
            string piece = pieces[i];
            if (piece.Length > 0 && piece[^1] is '\r')
            {
                piece = piece[..^1];
            }

            string? line = transform(piece, !written);
            if (line is null)
            {
                continue;
            }

            if (written)
            {
                _ = sb.Append("    ");
            }

            _ = sb.Append(line);
            _ = sb.AppendLine();
            written = true;
        }

        return written;
    }
}
