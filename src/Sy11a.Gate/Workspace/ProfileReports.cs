namespace Sy11a.Gate.Workspace;

// The profile-mode error report (R-005). Shared by sy11a-lint and
// sy11a-arch, so neither tool depends on the other for it. Schema 1,
// status "error", no findings, the problems verbatim, exit 2. Lint
// calls it with no tool name, so its JSON stays byte-identical to
// today's; arch passes its name (sy11a-arch, set on the calling side)
// and the report writes it. Accepted and ExpiredVerdicts stay null so
// the error report serialises byte-identically to the schema-1
// baseline (the builders below set the same to null when empty).
public static class ProfileReports
{
    public static ProfileReport Error(string? baseRef, string? baseSha, string toolVersion, string createdUtc, IReadOnlyList<ProfileProblem> problems, string? tool = null)
        => new(1, "error", CheckExitCodes.ToolFailure, baseRef ?? string.Empty, baseSha, 0, toolVersion, createdUtc, [], [], [], problems, 0, tool);
}
