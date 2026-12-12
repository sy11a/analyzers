namespace Sy11a.Git.ReleasePlease;

// The commit the port reads: the sha of the commit, its message and the body
// of the pull request it belongs to. The JavaScript commit carries `files`
// and the rest of `pullRequest` as well, but the parse reads neither, so the
// port leaves them out.
internal sealed class ReleasePleaseCommit
{
    public ReleasePleaseCommit(string sha, string message, string? pullRequestBody = null)
    {
        Sha = sha;
        Message = message;
        PullRequestBody = pullRequestBody;
    }

    // `sha`
    public string Sha { get; }

    // `message`
    public string Message { get; }

    // `pullRequest.body`: the body of the pull request of the commit, or null
    // when the commit has no pull request.
    public string? PullRequestBody { get; }
}
