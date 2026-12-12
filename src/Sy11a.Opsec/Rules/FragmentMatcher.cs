using System.Text;
using Sy11a.Opsec.Inputs;

namespace Sy11a.Opsec.Rules;

// The matcher of the protected fragments (case 0013 R-012): both the fragment and the
// scanned text NFKC-normalised, then compared upper-invariant, ordinal - so a compatibility
// form of a protected name is the name. Binary content matches on the raw bytes with ASCII
// case folding over the fragment's UTF-8 bytes and its UTF-16 code units (LE and BE). The
// run's mask - every span every fragment and every shape matches in shown text, taken on
// the original text and masked once - lives in ProtectedText (m1 of the review over
// #1300 + #1305); the per-fragment mask kept here (Mask) is the one-shape original of it,
// the fold the run's spans are located with, and the row the small tests pin.
internal static class FragmentMatcher
{
    // Whether the folded text holds the fragment's needle, and at what index: a fragment
    // whose needle folded to nothing matches nothing.
    public static bool Contains(string folded, ProtectedFragment fragment, out int index)
    {
        ArgumentNullException.ThrowIfNull(folded);
        ArgumentNullException.ThrowIfNull(fragment);
        index = folded.IndexOf(fragment.Needle, StringComparison.Ordinal);
        return fragment.Needle.Length > 0 && index >= 0;
    }

    // The 1-based column of the match in the line as it was read: the index in the folded
    // form names the same character only when neither step moved anything - the
    // normalisation changed no character and the uppercasing changed no length. Anything
    // else, and the honest column is the start of the line: never guess wrong text (R-012).
    public static int ColumnOf(string line, string normalised, string folded, int index)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(normalised);
        ArgumentNullException.ThrowIfNull(folded);
        return string.Equals(normalised, line, StringComparison.Ordinal) && folded.Length == line.Length
            ? index + 1
            : 1;
    }

    // Whether the text as a whole holds the fragment (R-004: a scanned path).
    public static bool TextContains(string text, ProtectedFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(fragment);
        return Contains(Fold(text), fragment, out _);
    }

    // The text NFKC-normalised and uppercased invariantly: the one fold both sides of the
    // comparison go through.
    private static string Fold(string text)
        => text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    // Whether the raw bytes hold the fragment - its UTF-8 bytes, and the UTF-16 code units a
    // UTF-16 file spells it with (LE and BE), ASCII case folding on them both: the first
    // occurrence is enough - a finding names the blob, not every offset (R-012). The bytes
    // are folded for the call; a caller that scans many fragments over one blob folds once
    // itself and goes straight to the folded span (FoldedBytesContain below) - not one fold
    // of the blob per fragment.
    public static bool BytesContain(byte[] bytes, ProtectedFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(fragment);
        if (bytes.Length is 0)
        {
            return false;
        }

        return FoldedBytesContain(ProtectedFragment.FoldAscii(bytes), fragment);
    }

    // Whether the blob, already ASCII-folded by the caller once per file, holds the
    // fragment (R-012): the needles are the fragment's own folded copies
    // (ProtectedFragment), so the caller's fold of the blob is the only fold of the search
    // - through the vectorised span IndexOf, not a byte-by-byte walk per needle.
    public static bool FoldedBytesContain(ReadOnlySpan<byte> foldedBytes, ProtectedFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        if (BytesHoldNeedle(foldedBytes, fragment.FoldedUtf8Needle))
        {
            return true;
        }

        foreach (byte[] needle in fragment.FoldedUtf16Needles)
        {
            if (BytesHoldNeedle(foldedBytes, needle))
            {
                return true;
            }
        }

        return false;
    }

    // The needle in the folded bytes: the span search the runtime vectorises, on spans
    // already folded - the same equality the byte-by-byte walk judged.
    private static bool BytesHoldNeedle(ReadOnlySpan<byte> foldedBytes, ReadOnlySpan<byte> foldedNeedle)
    {
        if (foldedNeedle.Length is 0 || foldedBytes.Length < foldedNeedle.Length)
        {
            return false;
        }

        return foldedBytes.IndexOf(foldedNeedle) >= 0;
    }

    // The text with every span the fragment matches masked to `***` (R-013: the real path is
    // never printed). The spans the original spelling names case-insensitively ordinally go
    // first; then, while the fold of what is left still holds the needle, the leftmost match
    // is masked at its index when the fold maps character for character onto the text - and
    // a match no such mapping can name (the normalisation moved characters, the case fold
    // changed lengths) sends the whole text: a text known to hold a fragment is never shown
    // as though it held none, and what leaves here never holds the fragment under the same
    // fold.
    public static string Mask(string text, ProtectedFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(fragment);
        if (!TextContains(text, fragment))
        {
            return text;
        }

        string current = MaskSpelledSpans(text, fragment);
        while (true)
        {
            string normalised = current.Normalize(NormalizationForm.FormKC);
            string folded = normalised.ToUpperInvariant();
            if (!Contains(folded, fragment, out int index))
            {
                return current;
            }

            if (!string.Equals(normalised, current, StringComparison.Ordinal) || folded.Length != current.Length)
            {
                return "***";
            }

            string masked = current.Remove(index, fragment.Needle.Length).Insert(index, "***");
            if (string.Equals(masked, current, StringComparison.Ordinal))
            {
                // The needle is the mask itself (`***`): no replacement removes it, and the
                // loop would replace it with itself forever - the text is as masked as the
                // mask can make it.
                return current;
            }

            current = masked;
        }
    }

    // The spans the spelling itself names: every case-insensitive ordinal occurrence,
    // replaced one by one - a replacement that changes nothing (a fragment that is itself
    // `***`) ends the loop, not the run.
    private static string MaskSpelledSpans(string text, ProtectedFragment fragment)
    {
        string current = text;
        int at = current.IndexOf(fragment.Text, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            string masked = current.Remove(at, fragment.Text.Length).Insert(at, "***");
            if (string.Equals(masked, current, StringComparison.Ordinal))
            {
                break;
            }

            current = masked;
            at = current.IndexOf(fragment.Text, StringComparison.OrdinalIgnoreCase);
        }

        return current;
    }
}
