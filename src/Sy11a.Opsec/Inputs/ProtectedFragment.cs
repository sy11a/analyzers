using System.Text;

namespace Sy11a.Opsec.Inputs;

// One fragment of the protected list (R-010): the literal text of its line, the 1-based
// number of that line in the list file, and the forms the matcher compares (R-012): the
// NFKC-normalised, upper-invariant needle, and the byte forms the binary scan folds - the
// UTF-8 bytes, and the UTF-16 code units a UTF-16 file spells the fragment with, each
// byte form folded once here (ASCII case) for the searches over a blob folded once per
// file. The text never reaches a report - a finding names the line number only (R-013).
internal sealed record ProtectedFragment(string Text, int Line)
{
    public string Needle { get; } = Text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    public byte[] Utf8Bytes { get; } = Encoding.UTF8.GetBytes(Text);

    // The UTF-16 code-unit needles of the binary scan (R-012): a UTF-16 text file holds the
    // NUL units that make it binary, so the bytes are searched for the fragment's UTF-16LE
    // and UTF-16BE spellings too, ASCII case folding on the code units. A fragment with
    // non-ASCII characters - whose case that fold cannot fold - is searched besides as its
    // exact NFKC code units, upper and lower variant.
    public IReadOnlyList<byte[]> Utf16Needles { get; } = BuildUtf16Needles(Text);

    // The binary scan's needles folded once, here (R-012): the ASCII case fold of the
    // UTF-8 bytes and of the UTF-16 code units - the one copy every search of this
    // fragment uses, not a fold per scanned blob. (An initialiser cannot read the raw
    // properties beside it, so each folded twin builds from the text again.)
    public byte[] FoldedUtf8Needle { get; } = FoldAscii(Encoding.UTF8.GetBytes(Text));

    public IReadOnlyList<byte[]> FoldedUtf16Needles { get; } = BuildUtf16Needles(Text).Select(static needle => FoldAscii(needle)).ToArray();

    private static IReadOnlyList<byte[]> BuildUtf16Needles(string text)
    {
        List<byte[]> needles =
        [
            Encoding.Unicode.GetBytes(text),
            Encoding.BigEndianUnicode.GetBytes(text),
        ];

        if (text.Any(static ch => !char.IsAscii(ch)))
        {
            string normalised = text.Normalize(NormalizationForm.FormKC);
            string[] spellings = [normalised.ToUpperInvariant(), normalised.ToLowerInvariant()];
            foreach (string spelling in spellings)
            {
                needles.Add(Encoding.Unicode.GetBytes(spelling));
                needles.Add(Encoding.BigEndianUnicode.GetBytes(spelling));
            }
        }

        return needles;
    }

    // The ASCII fold of a whole array: the fragment's needles folded once at construction,
    // and the blob the matcher folds once per file - the one fold both sides of the binary
    // comparison go through (R-012).
    internal static byte[] FoldAscii(byte[] bytes)
    {
        byte[] folded = new byte[bytes.Length];
        for (int at = 0; at < folded.Length; at++)
        {
            folded[at] = FoldAscii(bytes[at]);
        }

        return folded;
    }

    // ASCII case folding of one byte: the letters fold, every other byte compares exactly -
    // the fold the binary scan promises (R-012).
    private static byte FoldAscii(byte b)
        => (uint)(b - 'A') <= 'Z' - 'A' ? (byte)(b + 0x20) : b;
}
