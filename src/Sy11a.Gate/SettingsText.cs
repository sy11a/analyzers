using System.Text;

namespace Sy11a.Gate;

// The decode of the bytes of a settings text (#844): every settings file
// the gates read is UTF-8, like the AI items the harnesses read. A UTF-8
// BOM is not part of the text and is dropped, the way a text reader drops
// it; a BOM of another encoding is an error, not a guess - the decode
// refuses it and names the encoding it found, and the reader that asked
// words the refusal into the shape of a problem its gate already reports.
// The decode lives here, once, below every reader of one: the settings
// file's own reader, the workspace's gate.json and the docs repository's
// tracked settings file all sit on this layer or above it, so the BOM
// table and the refusal words cannot drift between them.
public static class SettingsText
{
    // The text of the bytes, decoded as UTF-8, or null when the bytes open
    // with the BOM of another encoding: `refusal` then says what the file
    // is and what to do about it, worded to follow the name of the file
    // the reader gives. The UTF-32 marks are read before the UTF-16 ones,
    // for the low form of a UTF-32 BOM opens with the bytes of a UTF-16
    // BOM too. A file without such a BOM is decoded as UTF-8 whatever its
    // bytes hold, the way the readers decoded it before: a file that is
    // not valid UTF-8 keeps the answer of the JSON reader, not a new one
    // here.
    public static bool TryDecode(ReadOnlySpan<byte> bytes, out string? text, out string? refusal)
    {
        if (bytes is [0xFF, 0xFE, 0x00, 0x00, ..] or [0x00, 0x00, 0xFE, 0xFF, ..])
        {
            text = null;
            refusal = "is not UTF-8 (its first bytes are a UTF-32 BOM); save it as UTF-8";
            return false;
        }

        if (bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..])
        {
            text = null;
            refusal = "is not UTF-8 (its first bytes are a UTF-16 BOM); save it as UTF-8";
            return false;
        }

        // The UTF-8 BOM names the encoding of the file, not anything the
        // file holds; the text begins after it.
        int start = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        text = Encoding.UTF8.GetString(bytes[start..]);
        refusal = null;
        return true;
    }
}
