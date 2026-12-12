// Port of release-please 17.11.2 (Apache License 2.0, Copyright 2021 Google
// LLC), src/util/commit.ts, the function `postProcessCommits` and its helper
// `hasExtendedContext`. The full licence text is in THIRD-PARTY-NOTICES.md.

using System.Text;

namespace Sy11a.Git.ReleasePlease;

// The post-processing of a commit: the notes of the commit, and the note of
// the breaking change the body of the commit carries.
internal static class ReleasePleasePostProcess
{
    // `postProcessCommits`: the commit, with the text of its notes
    // post-processed, and with the note of the breaking change of its body.
    public static ChangelogCommit PostProcessCommits(ChangelogCommit commit)
    {
        foreach (ChangelogNote note in commit.Notes)
        {
            note.Text = PostProcessNote(note.Text);
        }

        string? breakingChange = MatchBreakingChange(commit.Body);
        if (breakingChange is null)
        {
            return commit;
        }

        // `commit.notes.find(note => note.title === 'BREAKING CHANGE')`: the
        // first note of that title.
        ChangelogNote? existingNote = null;
        foreach (ChangelogNote note in commit.Notes)
        {
            if (string.Equals(note.Title, "BREAKING CHANGE", StringComparison.Ordinal))
            {
                existingNote = note;
                break;
            }
        }

        if (existingNote is not null)
        {
            existingNote.Text += $"\n{breakingChange}";
        }
        else
        {
            commit.Notes.Add(new ChangelogNote("BREAKING CHANGE", breakingChange));
        }

        return commit;
    }

    // The text of a note: the lines of the text, and the lines that follow a
    // fourth-level header or a bullet, indented.
    private static string PostProcessNote(string text)
    {
        StringBuilder builder = new();
        int index = 0;
        bool extendedContext = false;

        foreach (string chunk in SplitLines(text))
        {
            if (index > 0 && HasExtendedContext(chunk) && !extendedContext)
            {
                string trimmed = JsText.Trim(builder.ToString());
                builder.Clear();
                builder.Append(trimmed).Append('\n');
                extendedContext = true;
            }

            if (chunk.Length is 0)
            {
                break;
            }

            if (extendedContext)
            {
                builder.Append("    ").Append(chunk).Append('\n');
            }
            else
            {
                builder.Append(chunk).Append(' ');
            }

            index++;
        }

        return JsText.Trim(builder.ToString());
    }

    // `note.text.split(/\r?\n/)`: the pieces of the text between the line
    // breaks of a CRLF and of a LF. A lone CR does not break a line.
    private static List<string> SplitLines(string text)
    {
        List<string> lines = [];
        int start = 0;

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not '\n')
            {
                continue;
            }

            int end = i;
            if (end > start && text[end - 1] is '\r')
            {
                end--;
            }

            lines.Add(text[start..end]);
            start = i + 1;
        }

        lines.Add(text[start..]);
        return lines;
    }

    // `hasExtendedContext`: the line starts a fourth-level header or a
    // bulleted list:
    //
    //   function hasExtendedContext(line) {
    //       if (line.match(/^#### |^[*-] /))
    //           return true;
    //       return false;
    //   }
    //
    // The regular expression has no `m` flag, so its `^` matches the start of
    // the line only, and not the start of every line.
    private static bool HasExtendedContext(string line)
    {
        if (line.StartsWith("#### ", StringComparison.Ordinal))
        {
            return true;
        }

        return line.Length > 1 && (line[0] is '*' or '-') && line[1] is ' ';
    }

    // The breaking change the body carries: the text of the first
    // `BREAKING-CHANGE:` of the body:
    //
    //   const breakingChangeMatch = commit.body?.match(/BREAKING-CHANGE:\s*(.*)/)
    //
    // The regular expression has no `g` flag, so it matches the first
    // `BREAKING-CHANGE:` of the body only. Its `\s` matches the WhiteSpace
    // and the LineTerminator characters, and its `.` matches every character
    // but the LineTerminator ones. The match without a text is no match: the
    // JavaScript asks for a text that is not empty.
    private static string? MatchBreakingChange(string body)
    {
        const string Marker = "BREAKING-CHANGE:";

        int marker = body.IndexOf(Marker, StringComparison.Ordinal);
        if (marker < 0)
        {
            return null;
        }

        int start = marker + Marker.Length;
        while (start < body.Length && JsText.IsWhiteSpace(body[start]))
        {
            start++;
        }

        int end = start;
        while (end < body.Length && !IsLineTerminator(body[end]))
        {
            end++;
        }

        if (end == start)
        {
            return null;
        }

        return JsText.Trim(body[start..end]);
    }

    // The LineTerminator characters of the JavaScript: LF, CR, LS and PS.
    private static bool IsLineTerminator(char character)
        => character is '\n' or '\r' or '\u2028' or '\u2029';
}
