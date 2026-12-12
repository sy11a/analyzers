using System.Text.Encodings.Web;

namespace Sy11a.Catalog.Cli;

// The escaping of ECMAScript's JSON.stringify, for catalog/rules.json: a release
// bumps the Sy11a.Analyzers source version with release-please's json updater
// (#1347), which parses the file and writes it back with JSON.stringify. The
// built-in encoders escape more than JSON.stringify does (a no-break space
// becomes  ), so the release would rewrite those lines and the next
// generate would put the escapes back. With this encoder both writers produce
// the same bytes: only a control character, a quote and a backslash are
// escaped, in JSON.stringify's forms (\b \t \n \f \r, else \u00xx in lower
// case); every other character is written as itself.
internal sealed class StringifyJsonEncoder : JavaScriptEncoder
{
    private StringifyJsonEncoder()
    {
    }

    internal static StringifyJsonEncoder Instance { get; } = new();

    // The longest form is \u00xx.
    public override int MaxOutputCharactersPerInputCharacter => 6;

    public override unsafe int FindFirstCharacterToEncode(char* text, int textLength)
    {
        ReadOnlySpan<char> span = new(text, textLength);
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (i + 1 < span.Length && char.IsSurrogatePair(c, span[i + 1]))
            {
                i++;
                continue;
            }

            // A lone surrogate is not a scalar value: it goes to the encoder,
            // and System.Text.Json writes U+FFFD in its place.
            if (char.IsSurrogate(c) || WillEncode(c))
            {
                return i;
            }
        }

        return -1;
    }

    public override unsafe bool TryEncodeUnicodeScalar(int unicodeScalar, char* buffer, int bufferLength, out int numberOfCharactersWritten)
    {
        string encoded = Encode(unicodeScalar);
        if (encoded.Length > bufferLength)
        {
            numberOfCharactersWritten = 0;
            return false;
        }

        encoded.AsSpan().CopyTo(new Span<char>(buffer, bufferLength));
        numberOfCharactersWritten = encoded.Length;
        return true;
    }

    public override bool WillEncode(int unicodeScalar) => unicodeScalar is < ' ' or '"' or '\\';

    private static string Encode(int unicodeScalar)
    {
        return unicodeScalar switch
        {
            '"' => "\\\"",
            '\\' => "\\\\",
            '\b' => "\\b",
            '\t' => "\\t",
            '\n' => "\\n",
            '\f' => "\\f",
            '\r' => "\\r",
            < ' ' => $"\\u{unicodeScalar:x4}",
            _ => char.ConvertFromUtf32(unicodeScalar),
        };
    }
}
