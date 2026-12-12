namespace Sy11a.Git.Inputs;

// The three answers one GitHub read can have: the value was read, there is
// nothing there, or GitHub could not be asked.
internal enum GitHubAnswerKind
{
    Found,
    NotFound,
    Unavailable,
}
