namespace Sy11a.Git.ReleasePlease;

// A reference of a conventional commit: the action of the footer that names
// it, the issue it names and the prefix of the issue. The JavaScript
// reference is a plain object; the action and the issue are filled in as the
// walk goes, so the port lets them change.
internal sealed class ChangelogReference
{
    // `prefix`
    public string Prefix { get; set; } = "#";

    // `action`
    public string Action { get; set; } = string.Empty;

    // `issue`
    public string Issue { get; set; } = string.Empty;
}
