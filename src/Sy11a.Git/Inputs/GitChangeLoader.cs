using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Git.Inputs;

// The loader of the change under check: it reads the branch, the shas, the
// commits, the paths and the pull request text.
//
// The loader never throws for a GitHub that cannot be reached: R-011 says
// what that means at the run point. A git that fails is a tool failure
// (SYG-GIT), and a pull request that does not exist is one too (SYG-PR).
internal static class GitChangeLoader
{
    // The problem ids of the loader: a GitHub that cannot be reached, a
    // pull request that does not exist, no base to compare against, and a
    // git that failed.
    internal const string GitHubProblemId = "SYG-GH";
    internal const string PullRequestProblemId = "SYG-PR";
    internal const string BaseProblemId = "SYG-BASE";
    internal const string GitProblemId = "SYG-GIT";

    public static async Task<GitChangeLoad> LoadAsync(
        GitChangeRequest request,
        IGitReader git,
        IGitHubReader gitHub,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(git);
        ArgumentNullException.ThrowIfNull(gitHub);

        try
        {
            return await LoadCoreAsync(request, git, gitHub, ct).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            // A git that failed and a command the read-only guard refused
            // are the same failure of the reader, and the reader is the
            // only thing here that runs git: the GitHub reader answers
            // with a reason instead of throwing.
            return GitChangeLoad.Failed(new ToolProblem(GitProblemId, ex.Message));
        }
    }

    private static async Task<GitChangeLoad> LoadCoreAsync(
        GitChangeRequest request,
        IGitReader git,
        IGitHubReader gitHub,
        CancellationToken ct)
    {
        string? currentBranch = request.Branch ?? await git.CurrentBranchAsync(ct).ConfigureAwait(false);
        string headSha = await git.ResolveShaAsync(request.Head, ct).ConfigureAwait(false);

        PullRequestRead pullRequest = await ReadPullRequestAsync(request, gitHub, currentBranch, ct).ConfigureAwait(false);
        if (pullRequest.Problem is { } problem)
        {
            return GitChangeLoad.Failed(problem);
        }

        string? branch = BranchUnderCheck(request, pullRequest, currentBranch);

        // The base side of the comparison: the ref the caller named, else the
        // pull request's own base, else the default branch's remote ref.
        string? baseRef;
        if (request.Base is { Length: > 0 } named)
        {
            baseRef = named;
        }
        else if (pullRequest.Text?.BaseRef is { Length: > 0 } pullRequestBase)
        {
            baseRef = "origin/" + pullRequestBase;
        }
        else
        {
            baseRef = await git.DefaultBaseRefAsync(ct).ConfigureAwait(false);
        }

        if (baseRef is null)
        {
            return GitChangeLoad.Failed(new ToolProblem(BaseProblemId, "no default branch found; pass --base"));
        }

        string baseSha = await git.MergeBaseAsync(baseRef, headSha, ct).ConfigureAwait(false);
        IReadOnlyList<GitCommit> commits = await git.CommitsAsync(baseSha, headSha, ct).ConfigureAwait(false);
        IReadOnlyList<ChangedPath> changedPaths = await git.ChangedPathsAsync(baseSha, headSha, ct).ConfigureAwait(false);
        GitChange change = new(branch, baseRef, baseSha, headSha, commits, changedPaths, pullRequest.Text);
        return GitChangeLoad.Loaded(change, pullRequest.GitHubUnavailable);
    }

    // The branch the change is on (R-010, R-012, R-030): the branch the
    // caller named, else the head branch of the pull request when the run
    // named one, else the branch of the checkout.
    //
    // The pull request is read before this is decided: the head branch of
    // a pull request is the branch under check, and the checkout of the
    // run says nothing about it (a merge runs from a checkout of the
    // default branch, and a local-ci runs from a detached worktree).
    private static string? BranchUnderCheck(
        GitChangeRequest request,
        PullRequestRead pullRequest,
        string? currentBranch)
    {
        if (request.Branch is { Length: > 0 } named)
        {
            return named;
        }

        if (request.PullRequest is not null
            && pullRequest.Text?.HeadRef is { Length: > 0 } head)
        {
            return head;
        }

        return currentBranch;
    }

    // The pull request text: read with gh when the run names a pull
    // request, taken from the command line when it names the planned text
    // of a pull request that does not exist yet.
    private static async Task<PullRequestRead> ReadPullRequestAsync(
        GitChangeRequest request,
        IGitHubReader gitHub,
        string? branch,
        CancellationToken ct)
    {
        if (request.PullRequest is not { } number)
        {
            return PlannedPullRequest(request, branch);
        }

        GitHubAnswer<PullRequestText> answer = await gitHub.ReadPullRequestAsync(number, ct).ConfigureAwait(false);
        if (answer.IsUnavailable)
        {
            if (request.GitHubRequired)
            {
                return new PullRequestRead(
                    Text: null,
                    GitHubUnavailable: null,
                    Problem: new ToolProblem(GitHubProblemId, answer.Reason ?? "GitHub could not be reached"));
            }

            return new PullRequestRead(Text: null, GitHubUnavailable: answer.Reason, Problem: null);
        }

        if (answer.IsNotFound)
        {
            return new PullRequestRead(
                Text: null,
                GitHubUnavailable: null,
                Problem: new ToolProblem(
                    PullRequestProblemId,
                    $"pull request #{number.ToString(CultureInfo.InvariantCulture)} not found"));
        }

        return new PullRequestRead(Text: answer.Value, GitHubUnavailable: null, Problem: null);
    }

    // The planned text of a pull request that does not exist yet: the
    // number and the base are unknown, and the head is the branch.
    private static PullRequestRead PlannedPullRequest(GitChangeRequest request, string? branch)
    {
        if (request.Title is null && request.BodyText is null)
        {
            return new PullRequestRead(Text: null, GitHubUnavailable: null, Problem: null);
        }

        PullRequestText planned = new(
            Number: null,
            Title: request.Title ?? string.Empty,
            Body: request.BodyText ?? string.Empty,
            BaseRef: null,
            HeadRef: branch,
            State: null);
        return new PullRequestRead(Text: planned, GitHubUnavailable: null, Problem: null);
    }

    // What the pull request read found: the text, the reason GitHub could
    // not be reached, or the problem that stopped the run.
    private sealed record PullRequestRead(
        PullRequestText? Text,
        string? GitHubUnavailable,
        ToolProblem? Problem);
}
