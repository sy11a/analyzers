namespace Sy11a.Gate.Settings;

// The rules of a path the settings file holds. A path is relative to the
// repository root: it names a file of the repository and nothing else,
// because the file is read on every machine the gate runs on, and a path
// that leaves the root would read a file of the machine instead.
internal static class SettingsPathRules
{
    // The problem of the path, or null when the path is a repository path.
    // The message names the rule the path broke, so the report says more
    // than "invalid path".
    public static string? Problem(string path)
    {
        // An empty path breaks the rule of the path and nothing else:
        // whether the key may be left out is a question of the section the
        // key belongs to, and the reader of the section asks it.
        if (path.Length is 0)
        {
            return "the path is empty";
        }

        if (path.Contains('\\', StringComparison.Ordinal))
        {
            return "the path must use '/' as its separator";
        }

        if (path[0] is '/')
        {
            return "the path must not be rooted";
        }

        // A ':' names a drive letter or an alternate stream of a file, and
        // both mean a path of the machine instead of a path of the
        // repository. No ':' is allowed anywhere in the path.
        if (path.Contains(':', StringComparison.Ordinal))
        {
            return "the path must not hold a ':'";
        }

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length is 0)
            {
                return "the path must not hold an empty segment";
            }

            if (segment is "." or "..")
            {
                return "the path must not hold a '.' or '..' segment";
            }

            // A segment that ends with a space or a dot names another file
            // on Windows than the one the file spells, so the gate would
            // read a file the repository does not have.
            if (segment.EndsWith(' ', StringComparison.Ordinal))
            {
                return "the path must not hold a segment that ends with a space";
            }

            if (segment.EndsWith('.', StringComparison.Ordinal))
            {
                return "the path must not hold a segment that ends with a dot";
            }
        }

        return null;
    }
}
