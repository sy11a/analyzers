using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// #841: the SY-NOPOLICY and SY-TIERLIST findings are emitted far from the predicate
// that refused a path, so they say "not trusted" without the reason. This appends the
// rejected raw spelling (a `.`/`..` segment, or a `\` on Unix) when one is recorded.
internal static class UntrustedSpellingNote
{
    // #870: only a path whose file name is one of fileNames is named.
    public static string ForAnyOf(IEnumerable<string> paths, IReadOnlyList<string> fileNames)
    {
        foreach (string fileName in fileNames)
        {
            if (For(paths, fileName) is { Length: > 0 } note)
            {
                return note;
            }
        }

        return string.Empty;
    }

    // The neutraliser itself lives in the gate (ShownText.Neutralise,
    // #1246): the gate and its build logger neutralise the same
    // consumer-controlled text in their own messages through it, and the
    // lint keeps delegating to it - one neutraliser, no second copy.
    public static string Neutralise(string text) => ShownText.Neutralise(text);

    public static string For(IEnumerable<string> paths, string? fileName)
    {
        foreach (string path in paths)
        {
            if (fileName is not null
                && !string.Equals(FileNameOf(path), fileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (PathHelper.TryFindUntrustedSpelling(path, out UntrustedSpelling reason))
            {
                return $"; {Neutralise(path)} {PathHelper.DescribeUntrustedSpelling(reason)}";
            }
        }

        return string.Empty;
    }

    // Path.GetFileName splits only on '/', so a backslash-spelled name (#841) would never match; split on both.
    private static string FileNameOf(string path)
    {
        int index = path.LastIndexOfAny(['/', '\\']);
        return index < 0 ? path : path[(index + 1)..];
    }
}
