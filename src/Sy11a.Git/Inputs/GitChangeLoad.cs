using Sy11a.Gate;

namespace Sy11a.Git.Inputs;

// What the load found: the change under check, or the problem that stopped
// it. `GitHubUnavailable` carries the reason when GitHub could not be
// reached and the run went on without it (R-011).
internal sealed record GitChangeLoad(GitChange? Change, ToolProblem? Problem, string? GitHubUnavailable)
{
    public static GitChangeLoad Loaded(GitChange change, string? gitHubUnavailable = null)
        => new(change, Problem: null, GitHubUnavailable: gitHubUnavailable);

    public static GitChangeLoad Failed(ToolProblem problem)
        => new(Change: null, Problem: problem, GitHubUnavailable: null);

    // The change of a load that succeeded. A load that failed carries a
    // problem, not a change.
    public GitChange LoadedChange => Change ?? throw new InvalidOperationException("the load carries no change");
}
