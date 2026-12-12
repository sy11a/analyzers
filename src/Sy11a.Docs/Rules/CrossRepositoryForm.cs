using System.Text.RegularExpressions;

namespace Sy11a.Docs.Rules;

// The form of a link that names another repository: `<repo>:<path>`.
//
// A link of this form names a file of another repository, and the gate
// cannot check it here: the file is not a file of this repository. The
// rule skips such a link.
//
// The name of the repository is a word that starts with a letter or a
// digit, and the path is the path of a file: it holds a '/' or a '.'. A
// name of one letter is a drive of the machine (`C:`) and no repository.
// A path of digits only holds no '/' and no '.', so a file of this
// repository with a line number (`x.md:12`) is no link of another
// repository.
internal static partial class CrossRepositoryForm
{
    // The separators a path of a file holds: a '/' or a '.'.
    private static readonly char[] _separators = ['/', '.'];

    // The form of a link of another repository: a name, a ':' and the path
    // of a file. The path does not start with '//', so a link of the
    // network is no link of another repository. The path holds no
    // separator of its own: the text behind the ':' is checked for one
    // before the pattern runs, and the pattern holds no backtracking. The
    // groups are named (MA0023) and the pattern carries a timeout
    // (MA0009).
    [GeneratedRegex(@"^(?<repo>[A-Za-z0-9][A-Za-z0-9._-]*):(?<path>(?!//)\S+)$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Pattern { get; }

    // True when the text names another repository and a path in it.
    //
    // The text is trimmed first: a link that names another repository may
    // hold spaces around it.
    internal static bool IsMatch(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string trimmed = text.Trim();

        // The path of the link is the text behind the ':', and it holds a
        // separator. The path is checked before the pattern runs: a long
        // text holds no backtracking, and a path of digits only is no path
        // of a file.
        int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0 || trimmed.IndexOfAny(_separators, colon + 1) < 0)
        {
            return false;
        }

        Match match = Pattern.Match(trimmed);
        if (!match.Success)
        {
            return false;
        }

        string repo = match.Groups["repo"].Value;
        if (repo.Length is 1)
        {
            // A drive of the machine (`C:`) and no repository.
            return false;
        }

        return true;
    }
}
