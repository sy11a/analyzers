namespace Sy11a.Git.Rules;

// The set of a `[...]` part: the ranges it lists, and whether it takes
// the characters outside them instead. A class never takes a slash: the
// glob is a pathname glob.
internal sealed record WildmatchClass(bool Negated, IReadOnlyList<(char Low, char High)> Ranges)
{
    public bool Accepts(char c) => c != '/' && InRanges(c) != Negated;

    private bool InRanges(char c)
    {
        foreach ((char low, char high) in Ranges)
        {
            if (c >= low && c <= high)
            {
                return true;
            }
        }

        return false;
    }
}
