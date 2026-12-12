using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// A hand-written <see cref="IGitHubReader"/> for the closing-keyword rule: it says per reference whether a number is a pull
/// request, and records every <c>IsPullRequestAsync</c> call.
/// </summary>
internal sealed class FakeReferenceReader : IGitHubReader
{
    public Dictionary<(string? OwnerRepo, int Number), GitHubAnswer<bool>> Answers { get; } = [];

    public GitHubAnswer<bool>? Fallback { get; init; }

    public List<(string? OwnerRepo, int Number)> Calls { get; } = [];

    public Task<GitHubAnswer<PullRequestText>> ReadPullRequestAsync(int number, CancellationToken ct)
        => Task.FromResult(GitHubAnswer<PullRequestText>.NotFound);

    public Task<GitHubAnswer<bool>> IsPullRequestAsync(string? ownerRepo, int number, CancellationToken ct)
    {
        Calls.Add((ownerRepo, number));
        GitHubAnswer<bool> answer = Answers.TryGetValue((ownerRepo, number), out GitHubAnswer<bool>? known)
            ? known
            : Fallback ?? GitHubAnswer<bool>.NotFound;
        return Task.FromResult(answer);
    }
}
