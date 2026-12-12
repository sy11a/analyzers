using System.Globalization;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The no-echo check of a refusal's shown text (case 0013 R-005, R-011): none of the words in any case, and no format
/// character (Unicode Cf) a list entry could carry into the text.
/// </summary>
internal static class NoEcho
{
    public static void AssertNone(string text, params string[] words)
    {
        foreach (string word in words)
        {
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(text.Any(static c => char.GetUnicodeCategory(c) is UnicodeCategory.Format), "the text holds a format character");
    }
}
