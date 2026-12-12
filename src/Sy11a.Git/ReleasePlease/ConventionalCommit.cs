namespace Sy11a.Git.ReleasePlease;

// The commit the parse returns: the shape of the JavaScript record
// `parseConventionalCommits` fills in. The JavaScript record carries
// `files` and `pullRequest` as well, but the parse fills them in with the
// values of the commit it reads, and the port leaves them out.
internal sealed class ConventionalCommit
{
    public ConventionalCommit(
        string sha,
        string message,
        string type,
        string? scope,
        string bareMessage,
        List<ChangelogNote> notes,
        List<ChangelogReference> references,
        bool breaking)
    {
        Sha = sha;
        Message = message;
        Type = type;
        Scope = scope;
        BareMessage = bareMessage;
        Notes = notes;
        References = references;
        Breaking = breaking;
    }

    // `sha`
    public string Sha { get; }

    // `message`: the header of the commit.
    public string Message { get; }

    // `type`
    public string Type { get; }

    // `scope`
    public string? Scope { get; }

    // `bareMessage`: the subject of the commit.
    public string BareMessage { get; }

    // `notes`
    public List<ChangelogNote> Notes { get; }

    // `references`
    public List<ChangelogReference> References { get; }

    // `breaking`: the commit carries a note of the title `BREAKING CHANGE`.
    public bool Breaking { get; }
}
