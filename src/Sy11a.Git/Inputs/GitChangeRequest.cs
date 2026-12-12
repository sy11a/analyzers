namespace Sy11a.Git.Inputs;

// What one `check` run asks for (case 0010 R-001): the refs to compare, the
// branch, the planned or final pull request text and whether the run needs
// GitHub.
//
// GitHub is needed where a rule reads live GitHub state (R-011): at
// local-ci and at merge a GitHub that cannot be reached fails the run, at
// pre-push and before create it only skips what needs it.
internal sealed record GitChangeRequest(
    string? Base,
    string Head,
    string? Branch,
    string? Title,
    string? BodyText,
    int? PullRequest,
    bool GitHubRequired);
