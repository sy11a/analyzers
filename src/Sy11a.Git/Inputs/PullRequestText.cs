namespace Sy11a.Git.Inputs;

// The text of the pull request under check: its number (null when the text
// comes from --title and --body-file, before the pull request exists), its
// title, its body, the refs it joins and its state. The rules read this
// text and nothing else.
internal sealed record PullRequestText(
    int? Number,
    string Title,
    string Body,
    string? BaseRef,
    string? HeadRef,
    string? State);
