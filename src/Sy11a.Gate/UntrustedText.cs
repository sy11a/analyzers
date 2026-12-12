using System.Buffers;
using System.Text;

namespace Sy11a.Gate.FileTree;

// The neutralised form of a text, the lint's own rule (#1051, #1246): a
// member of the FileTree UntrustedText that lives in this file only
// because its home folder already holds a file of the class's name - the
// two are the one partial class, and the neutraliser's callers reach it
// through the gate's own face of it (ShownText.Neutralise).
public static partial class UntrustedText
{
    // The same walk and the same escape rule as Show, but uncapped and
    // without a cut marker - the lint's findings quote a recorded value
    // whole. The one neutraliser: the gate's ShownText forwards here for
    // the layers the architecture holds to the gate alone (the build
    // logger), and the lint's UntrustedSpellingNote forwards here as
    // well, so no copy of the walk exists beside this one.
    public static string Neutralise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        StringBuilder builder = new(text.Length);
        int index = 0;
        while (index < text.Length)
        {
            bool decoded = Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out int consumed) is OperationStatus.Done;
            _ = builder.Append(decoded ? EscapeRune(rune) : Hex("\\u", text[index], "X4"));
            index += decoded ? consumed : 1;
        }

        return builder.ToString();
    }
}
