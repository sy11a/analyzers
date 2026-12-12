namespace Sy11a.Git.Inputs;

// The read-only GitHub reader of the gate (case 0010 R-005): it reads the
// pull request text and asks what a number is, and it never writes.
//
// A GitHub that cannot be reached or is not authenticated is answered with
// Unavailable and its reason, not thrown: R-011 decides what a missing
// GitHub means at the run point.
internal interface IGitHubReader
{
    // The reader of a repository: the gh CLI in that repository's working
    // directory, read-only. The command layer builds the reader here, so
    // that it never names the implementation.
    static IGitHubReader Create(string repositoryRoot) => new GhCliReader(repositoryRoot);

    // The text of the pull request: the number, the title, the body, the
    // refs it joins and its state.
    Task<GitHubAnswer<PullRequestText>> ReadPullRequestAsync(int number, CancellationToken ct);

    // Whether the number is a pull request; an issue is not one. The owner
    // and the repository are named when the caller knows them; the
    // repository of the working directory is used otherwise.
    Task<GitHubAnswer<bool>> IsPullRequestAsync(string? ownerRepo, int number, CancellationToken ct);
}
