using Sy11a.Gate;

namespace Sy11a.Lint.Cli.Profile;

// 0006 step 4 plan items 15 and 16 (S3e2 wiring + report severities): the
// outcome of preparing the profile overlay. null Path + null Hash means
// either no profile is named in gate.json (no overlay would be written)
// or the prepare step refused the profile (a non-empty Problems list
// names the reason: guard, restore, version, missing policy globalconfig).
// The caller surfaces every problem as a profile-report entry at exit 2.
// `Severities` is the profile's id -> lower-case severity map (plan item
// 16), extracted from the guard-checked text by `ProfileGuard.Severities`;
// null when no overlay was prepared.
internal sealed record ProfileOverlayOutcome(
    string? Path,
    string? Hash,
    IReadOnlyList<ToolProblem> Problems,
    IReadOnlyDictionary<string, string>? Severities = null);