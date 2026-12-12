using System.Globalization;

namespace Sy11a.Git.Rules;

// The text that names a set of paths in a message.
//
// It is the "first and N more" text every rule that names paths in a
// message uses, so that every such message names the paths the same way.
internal static class PathList
{
    // The paths the message names: the first one, and how many others
    // there are.
    public static string Describe(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (paths.Count is 0)
        {
            return string.Empty;
        }

        if (paths.Count is 1)
        {
            return paths[0];
        }

        int more = paths.Count - 1;
        return paths[0] + " and " + more.ToString(CultureInfo.InvariantCulture) + " more";
    }
}
