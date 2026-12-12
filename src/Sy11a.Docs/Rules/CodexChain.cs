using Sy11a.Docs.Repository;

namespace Sy11a.Docs.Rules;

// The chain of the `AGENTS.md` files that Codex reads (case 0009 R-042):
// the file of the root and the file of every directory above a directory,
// concatenated from the root to the leaf.
//
// The chain of a level holds the bytes of the levels at or above it: the
// level itself, its ancestors and the root. A level that holds no file
// counts no bytes.
//
// Codex cuts the chain at a fixed size, and only the file the cut falls
// in is a finding: the deeper levels of the same chain are past the cut
// too, and they get no finding of their own. A level is therefore
// reported when its chain is over the cut-off and the chain without it is
// not.
internal static class CodexChain
{
    // The levels whose chain is over the cut-off, in the ordinal order of
    // the directory: the directory and the size of its chain.
    //
    // A level is reported when its chain is over the cut-off and the
    // chain without the level is not: the cut falls in that file.
    //
    // The size of a chain is summed in a `long`: a chain of files of more
    // than 2 GiB passes the cut-off, and it does not wrap.
    public static IReadOnlyList<(string Directory, long Total)> FirstOver(
        IReadOnlyDictionary<string, int> levelBytes,
        int cutOff)
    {
        ArgumentNullException.ThrowIfNull(levelBytes);

        List<(string Directory, long Total)> over = [];

        foreach (string directory in levelBytes.Keys.Order(StringComparer.Ordinal))
        {
            long total = Size(Chain(levelBytes, directory), levelBytes);
            if (total > cutOff && total - levelBytes[directory] <= cutOff)
            {
                over.Add((directory, total));
            }
        }

        return over;
    }

    // The levels of the chain of the directory: the directory itself and
    // every level above it, the root first.
    //
    // A level that the map of the bytes does not hold is no level of the
    // chain: it counts no bytes and it is no file of the chain.
    public static IReadOnlyList<string> Chain(IReadOnlyDictionary<string, int> levelBytes, string directory)
    {
        ArgumentNullException.ThrowIfNull(levelBytes);
        ArgumentNullException.ThrowIfNull(directory);

        List<string> chain = [];
        string current = directory;

        while (true)
        {
            if (levelBytes.ContainsKey(current))
            {
                chain.Add(current);
            }

            if (current.Length is 0)
            {
                // The root is the last level of the chain.
                break;
            }

            current = RepositoryPaths.DirectoryOf(current);
        }

        // The levels come from the leaf to the root: the chain reads the
        // other way round.
        chain.Reverse();

        return chain;
    }

    // The size of the chain: the bytes of every level of it, summed in a
    // `long` so that a chain of more than 2 GiB does not wrap.
    private static long Size(IReadOnlyList<string> chain, IReadOnlyDictionary<string, int> levelBytes)
    {
        long total = 0;

        foreach (string level in chain)
        {
            total += levelBytes[level];
        }

        return total;
    }
}
