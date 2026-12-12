namespace Sy11a.Deps.Inputs;

// One answer of the discovery walk (case 0011 R-063): the problem that
// ended the walk — a root that is not a readable directory, or a root
// whose tree holds more repositories than the cap allows — or the
// groups the walk found, never both, with the lines naming what the
// walk did not read (R-063 as amended, PR #1020): a symbolic link it
// did not follow, a repository inside another repository's tree, a
// second checkout of a remote it already has, and a directory it may
// not read. A record, because the answer is data with value equality.
internal sealed record RootRepositoriesResult(
    string? Problem,
    IReadOnlyList<RepositoryGroup> Groups,
    IReadOnlyList<string> NotChecked)
{
    // The walk that refused: git was asked nothing yet.
    public static RootRepositoriesResult Refused(string problem) => new(problem, [], []);

    // The walk that finished: the groups, one per distinct remote, and
    // the not-checked lines of the walk.
    public static RootRepositoriesResult Read(IReadOnlyList<RepositoryGroup> groups, IReadOnlyList<string> notChecked)
        => new(Problem: null, groups, notChecked);

    public bool HasProblem => Problem is not null;
}
