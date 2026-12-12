namespace Sy11a.Git.ReleasePlease;

// The commit of the conventional-changelog format: the shape
// `getBlankConventionalCommit` returns in release-please, filled in as the
// walk of the parse tree goes. The JavaScript record also carries `mentions`,
// `merge` and `revert`; release-please never fills them, so the port leaves
// them out.
internal sealed class ChangelogCommit
{
    // `body`
    public string Body { get; set; } = string.Empty;

    // `subject`
    public string Subject { get; set; } = string.Empty;

    // `type`
    public string Type { get; set; } = string.Empty;

    // `scope`
    public string? Scope { get; set; }

    // `notes`
    public List<ChangelogNote> Notes { get; } = [];

    // `references`
    public List<ChangelogReference> References { get; } = [];

    // `header`
    public string Header { get; set; } = string.Empty;

    // `footer`
    public string? Footer { get; set; }
}
