namespace Sy11a.Test.Cli;

// One row of the policy-path table of `check --affected` (#1126): a policy
// path and the test projects that own it.
//
// The path is either an EXACT repository-relative path or the NAMED GLOB
// the table spells (`BannedSymbols*.txt`). The glob's `*` matches the
// characters of ONE file name and never crosses a directory separator, so
// the glob names the files of one directory and nothing else. There is no
// prefix matching anywhere: a path the row does not name is owned by no
// row, and a change that touches such a path keeps today's selection.
//
// The owners are project names: the project file's name without its
// extension (`Sy11a.Analyzers.Tests`), the same name `TestProject.Name`
// carries. A project is an owner of EVERY path it actually reads; the rows
// are not folded into one another.
//
// The path member is named `PolicyPath` and not `Path`: a member called
// `Path` shadows `System.IO.Path` inside the record, and the next edit in
// this file would silently mean the other one.
internal sealed record PolicyPathRow(string PolicyPath, IReadOnlyList<string> Owners)
{
    // The wildcard of the named glob: one `*` in the row's path.
    private const char Wildcard = '*';

    // Does this row own the changed path? An exact path matches itself
    // and nothing else; the named glob matches the file names its prefix
    // and suffix name, and never a name in another directory.
    public bool Matches(string repoRelativePath)
    {
        ArgumentNullException.ThrowIfNull(repoRelativePath);

        int star = PolicyPath.IndexOf(Wildcard, StringComparison.Ordinal);
        if (star < 0)
        {
            return string.Equals(PolicyPath, repoRelativePath, StringComparison.Ordinal);
        }

        string prefix = PolicyPath[..star];
        string suffix = PolicyPath[(star + 1)..];
        if (repoRelativePath.Length < prefix.Length + suffix.Length
            || !repoRelativePath.StartsWith(prefix, StringComparison.Ordinal)
            || !repoRelativePath.EndsWith(suffix, StringComparison.Ordinal))
        {
            return false;
        }

        // The wildcard covers the rest of ONE file name: a path with a
        // directory separator in between is not the named glob's file.
        string middle = repoRelativePath[prefix.Length..(repoRelativePath.Length - suffix.Length)];
        return !middle.Contains('/', StringComparison.Ordinal);
    }
}
