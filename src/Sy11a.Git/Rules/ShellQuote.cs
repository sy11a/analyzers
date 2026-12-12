namespace Sy11a.Git.Rules;

// The quoting of a text for a POSIX shell (case 0010 R-032).
//
// The fix commands of the naming rules carry a text the writer wrote: a
// title, a name of a branch. Such a text may hold a quote, a dollar, a
// backtick or a backslash, and a command that carries it between double
// quotes breaks, or runs what the text holds, when the writer pastes it.
//
// A single-quoted text is a literal for the shell: nothing in it is
// expanded and nothing in it ends it. The one character a single-quoted
// text cannot hold is the single quote itself, and the way to write it is
// to end the quoted text, let the shell read an escaped quote, and open
// the quoted text again.
internal static class ShellQuote
{
    // The text as a shell reads it: single-quoted, with every single quote
    // of the text written as '\'' (end the quoted text, an escaped quote,
    // begin the quoted text again).
    public static string Quote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }
}
