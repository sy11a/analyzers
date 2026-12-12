using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// SYA1004 (#1233): a path the test builds from the repository root, as the
// segments it names inside the repository. A segment the rule cannot name (an
// argument that is no literal, the hole of an interpolated string) is the
// wildcard `*`; a segment that holds one is a pattern, matched segment by
// segment (FileSystemName.MatchesSimpleExpression). The repository root itself
// is the path of no segments.
//
// TrailingSeparator records a path the source spells with a separator at its
// end (`"src/"`, `$"{root}/src/"`): the source says it names a directory.
internal sealed class RepositoryReadPath
{
    // The wildcard of a path segment the rule cannot name: a hole of an
    // interpolated string, or an argument that is no literal at all.
    public const string Wildcard = "*";

    public RepositoryReadPath(IReadOnlyList<string> segments, bool trailingSeparator)
    {
        Segments = segments;
        TrailingSeparator = trailingSeparator;
    }

    public static RepositoryReadPath Root { get; } = new([], trailingSeparator: false);

    public IReadOnlyList<string> Segments { get; }

    public bool TrailingSeparator { get; }

    // The path with the text of the rest appended: the rest is split on the
    // separator, and a rest that ends with one names a directory. An empty
    // rest is the path itself.
    public RepositoryReadPath Append(string rest)
    {
        string folded = PathHelper.FoldSeparatorsOnWindows(rest);
        string[] parts = folded.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool trailing = folded.EndsWith('/', StringComparison.Ordinal);
        if (parts.Length is 0)
        {
            return trailing ? new RepositoryReadPath(Segments, trailingSeparator: true) : this;
        }

        return new RepositoryReadPath([.. Segments, .. parts], trailing);
    }

    // The same path: the same segments, ordinal, and the same trailing
    // separator.
    public bool SameAs(RepositoryReadPath other)
        => TrailingSeparator == other.TrailingSeparator && Segments.SequenceEqual(other.Segments, StringComparer.Ordinal);

    // The wildcards of the file system's simple expression: '*' stands for any
    // run of characters, '?' for exactly one.
    public static bool HasWildcard(string segment)
        => segment.Contains('*', StringComparison.Ordinal) || segment.Contains('?', StringComparison.Ordinal);

    // One of the segments holds a wildcard: the path is a pattern.
    public static bool AnyWildcard(IReadOnlyList<string> segments)
    {
        foreach (string segment in segments)
        {
            if (HasWildcard(segment))
            {
                return true;
            }
        }

        return false;
    }
}
