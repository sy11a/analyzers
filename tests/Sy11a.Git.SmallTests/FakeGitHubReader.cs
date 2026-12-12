using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// A hand-written <see cref="IGitHubReader"/> that answers every pull request read with one fixed answer.
/// </summary>
internal sealed class FakeGitHubReader(GitHubAnswer<PullRequestText> answer) : IGitHubReader
{
    public List<int> Reads { get; } = [];

    public Task<GitHubAnswer<PullRequestText>> ReadPullRequestAsync(int number, CancellationToken ct)
    {
        Reads.Add(number);
        return Task.FromResult(answer);
    }

    public Task<GitHubAnswer<bool>> IsPullRequestAsync(string? ownerRepo, int number, CancellationToken ct)
        => Task.FromResult(GitHubAnswer<bool>.Found(value: true));
}
