namespace Sy11a.Git.ReleasePlease;

// A note of a conventional commit: the title of the note and its text. The
// JavaScript notes are plain objects; the text of the BREAKING CHANGE note
// is filled in as the walk goes, so the port lets it change.
internal sealed class ChangelogNote
{
    public ChangelogNote(string title, string text)
    {
        Title = title;
        Text = text;
    }

    // `title`
    public string Title { get; }

    // `text`
    public string Text { get; set; }
}
