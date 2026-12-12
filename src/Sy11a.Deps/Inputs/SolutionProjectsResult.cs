namespace Sy11a.Deps.Inputs;

// The projects one solution lists, or the one problem that withholds
// them (case 0011 R-001, plan ruling "Which projects SYV0022 reads"):
// repository-relative, forward slashes, `..` folded — a path that leaves
// the repository root is a problem, because the gate reads the projects
// of the repository, and a solution that points outside it names a
// project the gate cannot read.
internal sealed record SolutionProjectsResult(
    IReadOnlyList<string> Projects,
    string? Problem)
{
    public static SolutionProjectsResult Listed(IReadOnlyList<string> projects)
        => new(projects, Problem: null);

    public static SolutionProjectsResult Refused(string problem)
        => new([], problem);

    public bool IsRefused => Problem is not null;
}
