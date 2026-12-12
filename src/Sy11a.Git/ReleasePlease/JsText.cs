namespace Sy11a.Git.ReleasePlease;

// The JavaScript string semantics the port depends on. The JavaScript works on
// UTF-16 code units, as the C# string does, and its `trim` strips the
// ECMAScript WhiteSpace and LineTerminator characters, which are not the ones
// `string.Trim()` strips: it strips U+0085 and keeps U+FEFF.
internal static class JsText
{
    // `String.prototype.charAt`: the character at the index, or the empty
    // string when the index is outside the text.
    public static string CharAt(string text, int index)
    {
        if (index < 0 || index >= text.Length)
        {
            return string.Empty;
        }

        return text[index].ToString();
    }

    // `String.prototype.substring`: the text between the two indexes. The
    // indexes are clamped to the text and swapped when they cross.
    public static string Substring(string text, int start, int end)
    {
        int from = Math.Clamp(start, 0, text.Length);
        int to = Math.Clamp(end, 0, text.Length);
        if (from > to)
        {
            (from, to) = (to, from);
        }

        return text[from..to];
    }

    // `String.prototype.toLowerCase`: the text in lower case. The JavaScript
    // maps the text with the full Unicode case mapping, so a few characters
    // of the BMP, e.g. U+0130, lower-case to more than one code unit. The
    // port maps the code units one by one, which differs only for those
    // characters, and the text of the port compares with an ASCII text.
    public static string ToLowerCase(string text)
    {
        char[] lowered = new char[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            lowered[i] = char.ToLowerInvariant(text[i]);
        }

        return new string(lowered);
    }

    // `String.prototype.trim`: the text without the leading and the trailing
    // WhiteSpace and LineTerminator characters.
    public static string Trim(string text)
    {
        int start = 0;
        int end = text.Length;
        while (start < end && IsWhiteSpace(text[start]))
        {
            start++;
        }

        while (end > start && IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return text[start..end];
    }

    // `String.prototype.trimStart`: the text without the leading WhiteSpace
    // and LineTerminator characters.
    public static string TrimStart(string text)
    {
        int start = 0;
        while (start < text.Length && IsWhiteSpace(text[start]))
        {
            start++;
        }

        return text[start..];
    }

    // The ECMAScript WhiteSpace and LineTerminator characters: TAB, VT, FF, SP,
    // NBSP, ZWNBSP and the Unicode space separators, plus LF, CR, LS and PS.
    // They are the characters the `trim` strips, and the characters the `\s`
    // of a JavaScript regular expression matches.
    public static bool IsWhiteSpace(char character)
    {
        return character switch
        {
            '\u0009' or '\u000a' or '\u000b' or '\u000c' or '\u000d' or '\u0020' or '\u00a0'
                or '\u1680' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff' => true,
            >= '\u2000' and <= '\u200a' => true,
            _ => false,
        };
    }
}
