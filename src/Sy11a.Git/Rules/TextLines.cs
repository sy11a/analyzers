namespace Sy11a.Git.Rules;

// The lines of a text with the number each line carries in a report: the
// text splits on the newline, and the first line is line 1.
internal static class TextLines
{
    public static IEnumerable<(string Text, int Number)> Numbered(string text)
    {
        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            yield return (lines[index], index + 1);
        }
    }
}
