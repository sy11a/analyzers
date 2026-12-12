namespace Sy11a.Opsec.Inputs;

// The command as a failure names it: git and its arguments, joined the way they ran. The
// arguments are the gate's own words, so a failure may name them; the gate's own copy of the
// runner's internal wording (BoundedGit.CommandText), which another assembly cannot read.
internal static class GitCommandText
{
    public static string Of(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return "git " + string.Join(' ', arguments);
    }
}
