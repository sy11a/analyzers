namespace Sy11a.Git.Inputs;

// The change under check: the branch it happens on, the base and the head
// side of the comparison, the commits between them, the paths they change
// and the pull request text, when there is one. The rules read this model
// and nothing else.
internal sealed record GitChange(
    string? Branch,
    string BaseRef,
    string BaseSha,
    string HeadSha,
    IReadOnlyList<GitCommit> Commits,
    IReadOnlyList<ChangedPath> ChangedPaths,
    PullRequestText? PullRequest);
