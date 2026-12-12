namespace Sy11a.Gate.FileTree;

// The one wording of a refused report write, for every gate (#794): the
// review is that the wording of a refusal must not drift
// between the gates, so the reasons of the `sarif: none (…)` line live
// here and the gates build their refusals through these builders. It
// grew out of Deps' CheckReportWriter, and Deps and Docs go through it.
public static class TreeWriteMessages
{
    // The one-line reasons the last stdout line carries when no report
    // was written: an agent that reads only stdout sees why.
    public const string LinkReason = "a symbolic link stands on the report path inside the repository";
    public const string UnreadableReason = "the report path cannot be inspected";
    public const string DirectoryReason = "the report directory cannot be created";
    public const string WriteReason = "the report file cannot be written";
    public const string ExistsReason = "the report file already exists";

    // A link on the report path below the repository root, as the refusal
    // the report names: the segment as the walk reached it, and the
    // reason that says what it is.
    public static TreeWriteRefusal Link(TreeObstruction obstruction)
    {
        return new(
            $"{obstruction.Named} is a symbolic link; the report would leave the repository through it",
            $"{LinkReason}: {obstruction.Named}");
    }

    // The refusal of an obstruction on the report path, or null when the
    // way is clear: the walk hands back the first segment it cannot take,
    // and the run refuses it as a link or as unreadable. One place, so
    // the walk of the directory and the walk of the report file refuse
    // alike (#915).
    public static TreeWriteRefusal? FromObstruction(TreeObstruction? obstruction)
    {
        if (obstruction is not { } found)
        {
            return null;
        }

        return found.Unreadable ? Unreadable(found) : Link(found);
    }

    // A segment of the report path whose link state the file system would
    // not tell, as the refusal the report names: the run treats it as a
    // link, and what it hides is not written through.
    public static TreeWriteRefusal Unreadable(TreeObstruction obstruction)
    {
        return new(
            $"the attributes of {obstruction.Named} cannot be read; the run treats it as a link",
            $"{UnreadableReason}: {obstruction.Named}");
    }

    // A directory of the report path that cannot be created (a tracked
    // file in the way, a read-only checkout), as the refusal of the run.
    public static TreeWriteRefusal Directory(string message)
        => new(message, OneLine(DirectoryReason, message));

    // A report file that cannot be written, as the refusal of the run.
    public static TreeWriteRefusal Write(string message)
        => new(message, OneLine(WriteReason, message));

    // A target a no-replace move refused to take, as the refusal of the
    // run: the file is somebody else's — planted while the run was
    // drafting — and the write left it as it was instead of clobbering
    // it, the contract the old create-new write kept.
    public static TreeWriteRefusal Exists(string path)
        => new($"{path} already exists; the write left it as it was", $"{ExistsReason}: {path}");

    // The reason of the last stdout line is one line, whatever the
    // exception said.
    private static string OneLine(string reason, string message)
    {
        int newline = message.IndexOf('\n', StringComparison.Ordinal);
        string first = newline < 0 ? message : message[..newline];
        return $"{reason}: {first.TrimEnd()}";
    }
}
