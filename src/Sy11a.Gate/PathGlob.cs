using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Sy11a.Gate;

// The glob of a path, as the rules of the gates and the settings file write
// it (case 0010 R-050, R-051, R-053).
//
// A glob is read against the whole path, repository-relative and with '/'
// as the separator: a glob without a '/' names a path at the root of the
// repository and never a name anywhere in it.
//
// The regex of a glob is built once and kept, so that a rule may ask about
// a path as often as it wants.
//
// The matcher lived in the git gate first (Sy11a.Git.Rules.PathGlob); the
// opsec gate's allowPaths entries (case 0013 R-030) ask the same question
// of the same globs, so the one matcher moved down to the shared library.
// The git gate keeps its own name for it over this implementation, the way
// a gate binds the shared report writer (GateReportWriter, SYA0103).
public static class PathGlob
{
    // The regexes of the globs, one per glob, compared by ordinal.
    private static readonly ConcurrentDictionary<string, Regex> _patterns = new(StringComparer.Ordinal);

    // Whether the glob names the path.
    public static bool IsMatch(string glob, string path)
    {
        ArgumentNullException.ThrowIfNull(glob);
        ArgumentNullException.ThrowIfNull(path);

        Regex pattern = _patterns.GetOrAdd(
            glob,
            static name => new Regex(ToPattern(name), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));

        return pattern.IsMatch(path);
    }

    // Whether one of the globs of the settings names the path. A glob
    // written `./x` or `/x` names the repository-relative `x`.
    public static bool AnyMatch(IReadOnlyList<string> globs, string path)
    {
        ArgumentNullException.ThrowIfNull(globs);
        ArgumentNullException.ThrowIfNull(path);

        foreach (string glob in globs)
        {
            if (IsMatch(FromRoot(glob), path))
            {
                return true;
            }
        }

        return false;
    }

    // A settings path written `./x` or `/x` names the repository-relative `x`.
    public static string FromRoot(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (path.StartsWith("./", StringComparison.Ordinal))
        {
            return path[2..];
        }

        if (path.StartsWith('/', StringComparison.Ordinal))
        {
            return path[1..];
        }

        return path;
    }

    // The regex of the glob.
    //
    // The glob is read against the whole path, so the regex is anchored at
    // both ends. A `**/` is zero or more whole directories, a `**` that is
    // not followed by a '/' is anything, a `*` is a run of characters that
    // is not a separator, a `?` is one character that is not a separator,
    // and every other character is itself.
    private static string ToPattern(string glob)
    {
        StringBuilder pattern = new();
        StringBuilder literal = new();
        pattern.Append(@"\A");

        int index = 0;
        while (index < glob.Length)
        {
            char current = glob[index];
            if (current is not ('*' or '?'))
            {
                literal.Append(current);
                index++;
                continue;
            }

            if (literal.Length > 0)
            {
                pattern.Append(Regex.Escape(literal.ToString()));
                literal.Clear();
            }

            if (current == '?')
            {
                pattern.Append("[^/]");
                index++;
                continue;
            }

            if (index + 1 < glob.Length && glob[index + 1] == '*')
            {
                // A `**`: anything, or zero or more whole directories when
                // a '/' follows it.
                index += 2;
                if (index < glob.Length && glob[index] == '/')
                {
                    index++;
                    pattern.Append("(?:[^/]+/)*");
                }
                else
                {
                    pattern.Append(".*");
                }
            }
            else
            {
                // A `*`: a run of characters that is not a separator.
                pattern.Append("[^/]*");
                index++;
            }
        }

        if (literal.Length > 0)
        {
            pattern.Append(Regex.Escape(literal.ToString()));
        }

        pattern.Append(@"\z");
        return pattern.ToString();
    }
}
