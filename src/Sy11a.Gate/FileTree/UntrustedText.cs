using System.Buffers;
using System.Globalization;
using System.Text;

namespace Sy11a.Gate.FileTree;

// The shown form of an untrusted name or path on its way into a problem
// line (#1246 m2): the names of a tree the gate removes are the tree's own
// - a checkout of the repository under test and whatever its build wrote -
// and a problem line reaches the console, a report and a document. So
// every character that could forge a line, an escape or an inline code
// span is written in its escaped form: a control character (C0, so CR, LF,
// TAB and ESC, DEL and the C1 range), a format character (a bidi override,
// a tag character), the line and paragraph separators and the backtick
// become \uXXXX (\UXXXXXXXX outside the BMP), and a backslash is doubled,
// so a name that spells \u000A itself cannot pass for an escaped newline.
// A byte of a raw name that is not UTF-8 is written as \xHH: the kernel's
// names are bytes, and the shown form names each byte the name holds.
//
// This is the rule of the lint's UntrustedSpellingNote.Neutralise and of
// GitStderrSanitiser: it lives here, in the gate's FileTree layer, so that
// both the gate and sy11a-test (which may not reference the lint) can use
// it - the FileTree layer may use nothing but the host (architecture.yaml),
// and every layer that removes or sweeps a tree may use the FileTree layer.
//
// The shown form is capped: a name at NameCap characters, any other text at
// TextCap. The cut is only ever at the end of an escape or of a rune, and a
// cut text ends with a marker that says so. A path that is shown one name at
// a time (JoinName) is capped as a whole at TextCap too: a deep tree cannot
// make a problem line of unbounded length out of names that are each short.
public static partial class UntrustedText
{
    // The cap of a shown name: a kernel name is at most 255 bytes, and its
    // shown form up to four times as long; a problem line names it in full
    // up to this many characters.
    public const int NameCap = 128;

    // The cap of any other shown text: a path, or the message of an
    // exception that carries one.
    public const int TextCap = 4 * 1024;

    // The marker a shown text or path ends with when it was cut at TextCap.
    public const string CutMarker = " [cut]";

    // The shown form of a text the caller holds as a string: walked by
    // rune, so a character outside the BMP is judged as the one character
    // it is, and a lone surrogate is written out as \uXXXX.
    public static string Show(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        StringBuilder builder = new(Math.Min(text.Length, TextCap));
        int index = 0;
        while (index < text.Length)
        {
            bool decoded = Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out int consumed) is OperationStatus.Done;
            string segment = decoded ? EscapeRune(rune) : Hex("\\u", text[index], "X4");
            if (!TryAppend(builder, segment, TextCap))
            {
                return builder.Append(CutMarker).ToString();
            }

            index += decoded ? consumed : 1;
        }

        return builder.ToString();
    }

    // The shown form of a raw name, the bytes the kernel holds (without a
    // terminating NUL): the UTF-8 runes in their shown form, and every
    // byte that is not part of one as \xHH. A cut name ends with the count
    // of the bytes the whole name has.
    public static string ShowName(ReadOnlySpan<byte> name)
    {
        StringBuilder builder = new(Math.Min(name.Length, NameCap));
        int index = 0;
        while (index < name.Length)
        {
            int consumed = AppendNamePart(builder, name[index..]);
            if (consumed is 0)
            {
                return builder.Append(CultureInfo.InvariantCulture, $" [cut: {name.Length} bytes]").ToString();
            }

            index += consumed;
        }

        return builder.ToString();
    }

    // The shown form of a path one entry deeper: the shown path of its
    // directory, a slash and the entry's raw name in its shown form
    // (ShowName). Null when the joined path would pass TextCap: the name is
    // joined whole or not at all, so the cut is never inside a name, and
    // the caller ends the path with CutMarker instead.
    public static string? JoinName(string shownDirectory, ReadOnlySpan<byte> name)
    {
        ArgumentNullException.ThrowIfNull(shownDirectory);

        string joined = shownDirectory + "/" + ShowName(name);
        return joined.Length > TextCap ? null : joined;
    }

    // One rune of a raw name, or the bytes of a sequence that is not one,
    // appended whole: the count of the bytes it took, or zero when it did
    // not fit inside the cap.
    private static int AppendNamePart(StringBuilder builder, ReadOnlySpan<byte> rest)
    {
        OperationStatus status = Rune.DecodeFromUtf8(rest, out Rune rune, out int consumed);
        string segment = status is OperationStatus.Done ? EscapeRune(rune) : InvalidBytes(rest[..Math.Max(consumed, 1)]);
        return TryAppend(builder, segment, NameCap) ? Math.Max(consumed, 1) : 0;
    }

    // The bytes of a sequence that is not UTF-8, each as \xHH.
    private static string InvalidBytes(ReadOnlySpan<byte> bytes)
    {
        StringBuilder builder = new(bytes.Length * 4);
        foreach (byte value in bytes)
        {
            _ = builder.Append(Hex("\\x", value, "X2"));
        }

        return builder.ToString();
    }

    // The shown form of one rune: the backslash doubled, the backtick and
    // every control, format, line and paragraph character escaped, and
    // every other rune as itself. GitStderrSanitiser escapes a git's
    // stderr rune by rune with it too, so the gate spells the rule once.
    internal static string EscapeRune(Rune rune)
    {
        if (rune.Value is '\\')
        {
            return "\\\\";
        }

        if (rune.Value is not '`' && !IsLineOrControl(rune))
        {
            return rune.ToString();
        }

        return rune.IsBmp ? Hex("\\u", rune.Value, "X4") : Hex("\\U", rune.Value, "X8");
    }

    private static string Hex(string prefix, int value, string format)
        => prefix + value.ToString(format, CultureInfo.InvariantCulture);

    // One segment, written whole or not at all: a segment that does not
    // fit inside the cap is not written, so the cap never cuts an escape
    // or a surrogate pair in half.
    private static bool TryAppend(StringBuilder builder, string segment, int cap)
    {
        if (builder.Length + segment.Length > cap)
        {
            return false;
        }

        _ = builder.Append(segment);
        return true;
    }

    // Whether the character never reaches a problem line as itself: the
    // control characters (C0, DEL and the C1 range), the format characters
    // (the bidi controls and the tag characters) and the line and
    // paragraph separators.
    private static bool IsLineOrControl(Rune rune)
    {
        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control
            or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator;
    }
}
