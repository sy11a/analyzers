using System.Text;

namespace Sy11a.Opsec.Inputs;

// One blob as the scanner reads it (R-012): the raw bytes always, and the text when the blob
// is not binary. Binary is a NUL byte in the first 8000 bytes and nothing else: a blob with
// no NUL there that is not valid UTF-8 is still text for the shape rules - decoded totally,
// one character per byte (Latin-1 maps every byte to itself), so the ASCII shapes stay at
// their byte offsets and the columns stay honest - beside the bytes the fragment scan
// reads, so nothing that cannot be read as text escapes the scan. One leading U+FEFF goes
// after the decode, the way the shared text reads answer a BOM an editor wrote.
internal sealed record ScannedBlob(string Path, byte[] Bytes, string? Text)
{
    private const int BinaryProbeBytes = 8000;

    private static readonly UTF8Encoding _strictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    internal static ScannedBlob Of(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.AsSpan(0, Math.Min(bytes.Length, BinaryProbeBytes)).Contains((byte)0))
        {
            return new ScannedBlob(path, bytes, Text: null);
        }

        try
        {
            string text = _strictUtf8.GetString(bytes);
            return new ScannedBlob(path, [], text is ['\uFEFF', ..] ? text[1..] : text);
        }
        catch (DecoderFallbackException)
        {
            // No NUL, but no strict UTF-8 either: the rules read a total decode (every
            // byte its own character), and the bytes stay for the fragment scan - the
            // shape rules see the content, and the byte scan is unchanged.
            return new ScannedBlob(path, bytes, Encoding.Latin1.GetString(bytes));
        }
    }
}
