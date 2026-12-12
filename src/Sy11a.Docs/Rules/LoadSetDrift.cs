namespace Sy11a.Docs.Rules;

// The drift between the two start sets (case 0009 R-083): the files that
// one of the two sets holds and the other one does not.
//
// The two sets are compared by the path of their files, and the rule
// gives every file the path of its real file: two names of one real file
// are one file of the comparison.
//
// The files of Claude Code come first, and the files of opencode after
// them, each group in the ordinal order of the path: the report of a run
// does not depend on the order of the index.
internal static class LoadSetDrift
{
    // The comparison of the two sets: every file that only one of them
    // holds, with the number of its bytes and the side it is on.
    //
    // The comparison is pure: it reads no file and it knows no
    // repository. The paths of the two sets are the paths the files have
    // in the sets, and a file that both sets hold is no file of the
    // drift.
    public static IReadOnlyList<DriftEntry> Compare(
        IReadOnlyDictionary<string, int> claude,
        IReadOnlyDictionary<string, int> opencode)
    {
        ArgumentNullException.ThrowIfNull(claude);
        ArgumentNullException.ThrowIfNull(opencode);

        List<DriftEntry> drift = [];

        foreach ((string path, int bytes) in claude)
        {
            if (!opencode.ContainsKey(path))
            {
                drift.Add(new DriftEntry(path, bytes, DriftSide.ClaudeOnly));
            }
        }

        foreach ((string path, int bytes) in opencode)
        {
            if (!claude.ContainsKey(path))
            {
                drift.Add(new DriftEntry(path, bytes, DriftSide.OpencodeOnly));
            }
        }

        drift.Sort((left, right) => Order(left, right));

        return drift;
    }

    // The order of two files of the drift: the side of the file first
    // (the files of Claude Code before the files of opencode), and the
    // path of it after that.
    private static int Order(DriftEntry left, DriftEntry right)
    {
        int side = left.Side.CompareTo(right.Side);
        return side is not 0 ? side : string.CompareOrdinal(left.Path, right.Path);
    }
}
