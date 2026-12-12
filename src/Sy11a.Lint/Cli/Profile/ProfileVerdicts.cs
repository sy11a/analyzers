using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.Cli.Profile;

// The workspace's verdict entries (case 0006 R-080): the read the profile
// check does before the build. A malformed file fails the run with
// SY-WORKSPACE, exit 2, exactly like a malformed gate.json. The file is
// read from the workspace in place; the gate never writes it (R-082) and
// never reads verdicts.proposed.yaml.
//
// The entries live in this type, in the profile layer, because the verdict
// types belong to the verdicts library, which the command layer may not
// name; the command layer holds the entries through this one type.
internal sealed class ProfileVerdicts(IReadOnlyList<VerdictEntry> entries)
{
    // The entries the finalisation reads.
    internal IReadOnlyList<VerdictEntry> Entries { get; } = entries;

    // The read itself: on a malformed file the check command's own error-
    // report writer writes the SY-WORKSPACE report and the failure's exit
    // code comes back to the caller (which returns it before the build).
    internal static ProfileVerdicts ReadOrFail(
        string workspaceFullPath,
        string baseRef,
        string toolVersion,
        out int? failureExitCode)
    {
        IReadOnlyList<VerdictEntry> read = ProfileErrorReport.Check.ReadOrFail(
            workspaceFullPath,
            baseRef,
            toolVersion,
            static (string ws, out IReadOnlyList<VerdictEntry> entries, out string? error) => VerdictFile.TryReadWorkspace(ws, out entries, out error),
            out failureExitCode);
        return new ProfileVerdicts(read);
    }
}
