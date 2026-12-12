namespace Sy11a.Git.Inputs;

// The answer of one GitHub read (case 0010 R-011): the value that was read,
// "there is none" (NotFound), or "GitHub could not be asked" (Unavailable)
// with the reason why.
//
// A GitHub that is not there or not reachable is answered, not thrown: the
// caller decides what a missing GitHub means at its run point.
internal sealed record GitHubAnswer<T>
{
    public GitHubAnswerKind Kind { get; init; }

    public T? Value { get; init; }

    public string? Reason { get; init; }

    public bool IsFound => Kind is GitHubAnswerKind.Found;

    public bool IsNotFound => Kind is GitHubAnswerKind.NotFound;

    public bool IsUnavailable => Kind is GitHubAnswerKind.Unavailable;

    // The value that was read.
    public static GitHubAnswer<T> Found(T value) => new() { Kind = GitHubAnswerKind.Found, Value = value };

    // There is nothing there.
    public static GitHubAnswer<T> NotFound { get; } = new() { Kind = GitHubAnswerKind.NotFound };

    // GitHub could not be asked; the reason says why.
    public static GitHubAnswer<T> Unavailable(string reason)
        => new() { Kind = GitHubAnswerKind.Unavailable, Reason = reason };
}
