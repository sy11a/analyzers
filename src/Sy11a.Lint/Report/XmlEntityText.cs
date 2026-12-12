using System.Globalization;
using System.Text;

namespace Sy11a.Lint.Report;

// The entity references of XML text, decoded the way the XML reader under
// MSBuild decodes them: the five predefined ones (&lt; &gt; &amp; &quot;
// &apos;) and character references (&#102; &#x66;). MSBuild declares no
// other entity: any other reference makes the file fail to load. MSBuild's
// reader does not check characters: &#0; and a lone surrogate (&#xD800;)
// load and are decoded (measured with dotnet msbuild -getProperty).
internal static class XmlEntityText
{
    private static readonly char[] _referenceStops = [';', '&', '<'];

    // The decoded text; false when a reference is not one the scan decodes:
    // an unknown name or no ';' (the file does not load in MSBuild), or a
    // code point past U+10FFFF (measured: MSBuild loads &#x110000; as two
    // U+FFFD when the element holds no markup, and fails with MSB1025 next
    // to a comment or a CDATA section; unknown here, the strict side).
    public static bool TryDecode(string text, out string decoded)
    {
        StringBuilder result = new(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            int amp = text.IndexOf('&', i, StringComparison.Ordinal);
            int stop = amp < 0 ? text.Length : amp;
            _ = result.Append(text, i, stop - i);
            if (amp < 0)
            {
                break;
            }

            if (!TryReadReference(text, amp, out string value, out int next))
            {
                decoded = text;
                return false;
            }

            _ = result.Append(value);
            i = next;
        }

        decoded = result.ToString();
        return true;
    }

    // The line with every reference that decodes replaced by its text and
    // every other '&' kept, and for each character of the result the index
    // in the line it comes from (its reference's '&').
    public static string DecodeLine(string line, List<int> sources)
    {
        StringBuilder result = new(line.Length);
        int i = 0;
        while (i < line.Length)
        {
            if (line[i] == '&' && TryReadReference(line, i, out string value, out int next))
            {
                _ = result.Append(value);
                sources.AddRange(Enumerable.Repeat(i, value.Length));
                i = next;
                continue;
            }

            _ = result.Append(line[i]);
            sources.Add(i);
            i++;
        }

        return result.ToString();
    }

    // The reference that starts at the '&' at `amp`: its text and the index
    // just past its ';'. The ';' is looked for up to the next '&' or '<'
    // only: a reference holds neither, and a line of '&' with no ';' is read
    // in linear time.
    private static bool TryReadReference(string text, int amp, out string value, out int next)
    {
        int semicolon = text.IndexOfAny(_referenceStops, amp + 1);
        next = semicolon + 1;
        value = string.Empty;
        if (semicolon < 0 || text[semicolon] != ';')
        {
            return false;
        }

        string name = text[(amp + 1)..semicolon];
        return name.StartsWith('#', StringComparison.Ordinal) ? TryReadCharacter(name, out value) : TryReadNamed(name, out value);
    }

    private static bool TryReadNamed(string name, out string value)
    {
        value = name switch
        {
            "lt" => "<",
            "gt" => ">",
            "amp" => "&",
            "quot" => "\"",
            "apos" => "'",
            _ => string.Empty,
        };
        return value.Length > 0;
    }

    // A character reference (#102 or #x66) of a code point up to U+10FFFF.
    private static bool TryReadCharacter(string name, out string value)
    {
        value = string.Empty;
        bool hex = name.StartsWith("#x", StringComparison.Ordinal);
        string digits = name[(hex ? 2 : 1)..];
        NumberStyles style = hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
        if (digits.Length is 0
            || !int.TryParse(digits, style, CultureInfo.InvariantCulture, out int code)
            || code is < 0 or > 0x10FFFF)
        {
            return false;
        }

        value = code <= char.MaxValue ? ((char)code).ToString() : char.ConvertFromUtf32(code);
        return true;
    }
}
