using System.Collections.Concurrent;

namespace Sy11a.Gate;

// #1447 (review m-C): the first pin this process took of each profile
// workspace (ProfileWorkspaceBind.Close, at the first sandbox plan of the
// run), so the report writer can decide from the outcome, not from a
// message: before a report goes into the workspace, the spelling must
// still reach the directory the plan pinned (WorkspaceErrorReport).
// SandboxRootPin.RequireUnchanged stops at the first failing pin of a
// sandbox, so a moved ancestor shared with the temp or the packages root
// names that root, not the workspace - the re-check here does not depend
// on that order. The first pin is kept: a later plan pins whatever the
// spelling reaches by then.
public static class WorkspacePinRecord
{
    private const string Moment = "before the gate writes into it";

    private static readonly ConcurrentDictionary<string, SandboxRootPin> _pins = new(StringComparer.Ordinal);

    internal static void Remember(SandboxRootPin pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        _ = _pins.TryAdd(Key(pin.Path), pin);
    }

    // Whether the host may write into the workspace (a report, arch init's
    // manifest, the census folder): true when no sandbox of this process
    // pinned it (no repository code ran with it), or when its spelling
    // still reaches the pinned directory; false on a mismatch or a
    // comparison that cannot answer.
    public static bool StillPinned(string workspaceFullPath) => MovedRefusal(workspaceFullPath) is null;

    // The writers' own guard (WorkspaceReportWriter, WorkspaceCensusWriter):
    // a write into a workspace that is no longer the pinned one throws the
    // SY-SANDBOX refusal (BuildSandboxException) instead of writing. The
    // callers check MovedRefusal first and report on stderr; this keeps a
    // writer from being reached past that check.
    public static void RequireStillPinned(string workspaceFullPath)
    {
        if (MovedRefusal(workspaceFullPath) is not { } moved)
        {
            return;
        }

        throw new BuildSandboxException(moved);
    }

    // The SY-SANDBOX reason a write into the workspace is withheld, or
    // null when StillPinned holds: the pin's own refusal, naming the
    // workspace and the remedy.
    public static string? MovedRefusal(string workspaceFullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceFullPath);
        if (!_pins.TryGetValue(Key(workspaceFullPath), out SandboxRootPin? pin))
        {
            return null;
        }

        try
        {
            SandboxRootPin.RequireUnchanged([pin], Moment);
            return null;
        }
        catch (BuildSandboxException ex)
        {
            return ex.Message;
        }
    }

    private static string Key(string path) => Path.TrimEndingDirectorySeparator(PathHelper.NormalizeAbsolute(path));
}
