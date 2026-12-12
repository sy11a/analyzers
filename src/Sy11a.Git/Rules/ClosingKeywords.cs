using System.Globalization;
using System.Text.RegularExpressions;

namespace Sy11a.Git.Rules;

// The closing keywords of GitHub, and the issue or pull request references
// they can close. A keyword is a whole word; a hyphen joins it to a word
// that is not a keyword.
internal static partial class ClosingKeywords
{
    // A closing reference in the text of a pull request (case 0010 R-065):
    // the line it stands on, the place it takes in that line, the
    // repository and the number it names, the keyword that made it a
    // reference and the text of the reference itself.
    internal sealed record ClosingReference(
        int Line,
        int Index,
        string? OwnerRepo,
        int Number,
        string Keyword,
        string Text);

    // GitHub's grammar for the names: an owner starts with a letter or a
    // digit and holds letters, digits and hyphens (39 at most); a repository
    // holds letters, digits, hyphens, underscores and dots (100 at most) and
    // is neither `.` nor `..`.
    private const string OwnerText = "[A-Za-z0-9][A-Za-z0-9-]{0,38}";
    private const string RepoText = @"(?!\.{1,2}(?![A-Za-z0-9_.-]))[A-Za-z0-9_.-]{1,100}";

    private const string ClosingText =
        @"(?<![\w-])(?<keyword>closes|closed|close|fixes|fixed|fix|resolves|resolved|resolve)(?![\w-]):?\s+"
        + "(?<ownerRepo>" + OwnerText + "/" + RepoText + @")?#(?<number>[0-9]+)\b";

    [GeneratedRegex(ClosingText, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ClosingPattern { get; }

    // The references of a text, one per keyword that names a number: the
    // line of the text, the place of the reference in that line, the
    // repository and the number, the keyword and the text of the match.
    public static IReadOnlyList<ClosingReference> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        List<ClosingReference> references = [];
        foreach ((string line, int lineNumber) in TextLines.Numbered(text))
        {
            foreach (Match match in ClosingPattern.Matches(line))
            {
                if (!int.TryParse(
                    match.Groups["number"].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int number))
                {
                    continue;
                }

                Group ownerRepo = match.Groups["ownerRepo"];
                references.Add(new ClosingReference(
                    lineNumber,
                    match.Index,
                    ownerRepo.Success ? ownerRepo.Value : null,
                    number,
                    match.Groups["keyword"].Value,
                    match.Value));
            }
        }

        return references;
    }
}
