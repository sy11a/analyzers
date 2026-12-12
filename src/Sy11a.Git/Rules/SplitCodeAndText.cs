namespace Sy11a.Git.Rules;

// The split of a repository into code and text (case 0010 R-064): the
// class of a path.
//
// The repository names the two sets in `git.splitCodeAndText`: the code
// paths and the text paths. The built-in text paths of R-050 (the
// documentation and the licence) are text as well, and a path that no set
// names is other.
//
// The sets are read in one order, and the first set that names the path
// wins: the text paths, then the code paths, then the built-in text paths.
// A path that two sets name is text, so the text set wins over the code
// set.
internal static class SplitCodeAndText
{
    // The class of the path: the text set names it, the code set names it,
    // the built-in text paths of R-050 name it, or no set names it.
    public static SplitClass ClassOf(
        string path,
        IReadOnlyList<string> codeGlobs,
        IReadOnlyList<string> textGlobs)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(codeGlobs);
        ArgumentNullException.ThrowIfNull(textGlobs);

        if (PathGlob.AnyMatch(textGlobs, path))
        {
            return SplitClass.Text;
        }

        if (PathGlob.AnyMatch(codeGlobs, path))
        {
            return SplitClass.Code;
        }

        return PathClasses.IsText(path, []) ? SplitClass.Text : SplitClass.Other;
    }
}
