using System.Globalization;
using System.Text;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The generated text of the fixture files that the size tests share.
/// </summary>
internal static class FixtureText
{
    /// <summary>
    /// ASCII text of exactly the bytes: lines of 'a' (at most 100 bytes each, the line ending counted), nothing Markdown reads as a fact.
    /// </summary>
    public static string Of(int bytes)
    {
        StringBuilder text = new(bytes);
        while (text.Length < bytes)
        {
            int line = Math.Min(100, bytes - text.Length);
            _ = text.Append('a', line - 1).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// A fixture entry whose content ends in "*N": the text before it and N bytes of generated text (see <see cref="Of"/>). Any other entry
    /// is returned as it is.
    /// </summary>
    public static string Expand(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        int star = entry.LastIndexOf('*', StringComparison.Ordinal);
        bool generated = star >= 0 && star < entry.Length - 1 && entry[(star + 1)..].All(c => char.IsAsciiDigit(c));
        return generated ? entry[..star] + Of(int.Parse(entry[(star + 1)..], CultureInfo.InvariantCulture)) : entry;
    }

    /// <summary>
    /// The number in the invariant culture.
    /// </summary>
    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
