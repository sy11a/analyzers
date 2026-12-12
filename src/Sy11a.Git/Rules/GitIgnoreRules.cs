namespace Sy11a.Git.Rules;

// Whether the `.gitignore` files of a head ignore a directory (case 0010
// R-068, S-6), with git's own semantics for a real directory git meets
// while it walks the tree:
//
// - A directory whose parent is ignored is ignored: git does not descend
//   into an excluded directory, so no line below it, and no `.gitignore`
//   inside it, can include it again.
// - For one directory, the lines of the `.gitignore` files of its
//   ancestors count, the shallowest file first and each file in its own
//   order, and the last line that matches decides: a deeper file
//   overrides a shallower one, a later line an earlier one, and a `!`
//   line that matches last includes the directory again.
// - Every probe is a directory, so a directory-only line (`bin/`) and a
//   name line (`bin`) both match it. `bin/**` names what is inside `bin`,
//   not `bin` itself.
//
// The rule reads only the `.gitignore` blobs of the head: core.excludesFile,
// the user's own ignore file and `.git/info/exclude` are never read, since a
// clone does not have them. Names compare ordinally, as git does with its
// default `core.ignorecase=false`.
internal sealed class GitIgnoreRules
{
    // The lines, the shallowest file first and each file in its own order.
    private readonly IReadOnlyList<GitIgnorePattern> _patterns;

    public GitIgnoreRules(IReadOnlyList<GitIgnorePattern> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);

        // The files that count for one directory are its ancestors, a
        // chain: the length of the directory orders them, and the stable
        // order keeps the lines of one file in file order.
        _patterns = [.. patterns.OrderBy(static pattern => pattern.BaseDirectory.Length)];
    }

    // Whether the head ignores the directory (repository-relative, no
    // trailing slash): it, or one of its ancestors, is excluded.
    public bool IsIgnoredDirectory(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        int slash = directory.IndexOf('/', StringComparison.Ordinal);
        while (slash >= 0)
        {
            if (IsExcluded(directory[..slash]))
            {
                return true;
            }

            slash = directory.IndexOf('/', slash + 1, StringComparison.Ordinal);
        }

        return IsExcluded(directory);
    }

    // The rules with one more line at the end of a `.gitignore` file (the
    // file need not be at the head): what the head would answer once the
    // fix of SYG0114 appended the line.
    public GitIgnoreRules WithAppended(string gitIgnorePath, string line)
    {
        ArgumentNullException.ThrowIfNull(gitIgnorePath);

        int slash = gitIgnorePath.LastIndexOf('/', StringComparison.Ordinal);
        string baseDirectory = slash < 0 ? string.Empty : gitIgnorePath[..slash];
        return new GitIgnoreRules([.. _patterns, .. GitIgnorePattern.Parse(baseDirectory, line)]);
    }

    // Whether the lines of its ancestors exclude this one directory: the
    // last line that matches decides, and a negated one includes it.
    private bool IsExcluded(string directory)
    {
        GitIgnorePattern? last = null;
        foreach (GitIgnorePattern pattern in _patterns)
        {
            if (Applies(pattern, directory) && Matches(pattern, directory))
            {
                last = pattern;
            }
        }

        return last is { Negated: false };
    }

    // Whether the line's file sits in an ancestor of the directory.
    private static bool Applies(GitIgnorePattern pattern, string directory)
    {
        return pattern.BaseDirectory.Length is 0
            || directory.StartsWith(pattern.BaseDirectory + "/", StringComparison.Ordinal);
    }

    // Whether the line matches the directory: an anchored glob against the
    // path relative to the line's file, any other against the last part.
    private static bool Matches(GitIgnorePattern pattern, string directory)
    {
        string relative = pattern.BaseDirectory.Length is 0 ? directory : directory[(pattern.BaseDirectory.Length + 1)..];
        if (pattern.Anchored)
        {
            return Wildmatch.IsMatch(pattern.Glob, relative);
        }

        int slash = relative.LastIndexOf('/', StringComparison.Ordinal);
        return Wildmatch.IsMatch(pattern.Glob, relative[(slash + 1)..]);
    }
}
