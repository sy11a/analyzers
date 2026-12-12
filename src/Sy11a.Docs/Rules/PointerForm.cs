namespace Sy11a.Docs.Rules;

// The form of the text of a `CLAUDE.md` that is a regular file.
internal static class PointerForm
{
    // The byte order mark (U+FEFF), which a file may begin with.
    private const char ByteOrderMark = (char)0xFEFF;

    // The shape of the text of a `CLAUDE.md` that is a regular file: the
    // pointer form, the empty file, or any other content.
    //
    // The pointer form is the text whose only non-blank line is the line
    // the pair names: `@AGENTS.md` for the `CLAUDE.md` of a directory,
    // `@../AGENTS.md` for the project file of it. The byte order mark is
    // dropped, the text is split on '\n' and every line is trimmed of
    // spaces, tabs and '\r', so a file that ends with a newline and one
    // that does not are the same file. A text with no non-blank line at
    // all is the empty file.
    internal static PointerText Classify(string text, string pointer)
    {
        string content = text.StartsWith(ByteOrderMark, StringComparison.Ordinal) ? text[1..] : text;

        int lines = 0;
        foreach (string line in content.Split('\n'))
        {
            string trimmed = line.Trim(' ', '\t', '\r');
            if (trimmed.Length is 0)
            {
                continue;
            }

            if (!string.Equals(trimmed, pointer, StringComparison.Ordinal))
            {
                return PointerText.Other;
            }

            lines++;
            if (lines > 1)
            {
                return PointerText.Other;
            }
        }

        return lines is 1 ? PointerText.Pointer : PointerText.Empty;
    }
}
