namespace Sy11a.Git.Inputs;

// One commit of the range under check: its sha, its parents (empty for the
// root commit) and its raw message. The message is what git's `%B` prints:
// the subject and the body, unwrapped, without the line break git stores
// at the end of it.
internal sealed record GitCommit(
    string Sha,
    IReadOnlyList<string> Parents,
    string Message);
