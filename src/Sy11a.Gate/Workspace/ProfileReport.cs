using System.Text.Json.Serialization;

namespace Sy11a.Gate.Workspace;

// The profile-mode report (R-004/R-005): one JSON document (camelCase,
// indented, schemaVersion 1) plus the compact Markdown rendering
// WorkspaceReportWriter derives from it. Failing holds the findings that
// intersect the change, nearby the rest in changed files, bypasses the
// pre-existing configuration lines that weaken a gated rule (shown, never
// failing — a later switch can promote them), and unchangedFileFindings
// counts everything else. Problems are the pipeline's tool problems
// verbatim; any problem means status error and exit 2. Tool names which
// tool wrote the report ("sy11a-lint" or "sy11a-arch"); lint leaves it null
// so its schema 1 output stays byte-identical, and arch sets it
// explicitly. Serialised as `tool`, omitted when null so consumers that
// only know schema 1 still parse the report.
//
// Accepted and ExpiredVerdicts are the verdict-shaped slices of the report
// (case 0006 R-080, R-081, R-082). Warnings is the warn-effect slice of
// the change (case 0006 step 4): findings whose rule's effect is `warn`
// are pulled out of the failing list, sorted like `failing` and never
// fail the run. The builders leave Accepted, ExpiredVerdicts and Warnings
// null when their list is empty so a report without verdicts or warnings
// serialises byte-identically to the schema-1 baseline; the workspace
// report writer drops the corresponding Markdown sections for the same
// reason.
//
// Sandbox is the build's sandbox line the 0001 check report prints
// (`bwrap`, or `none (platform)` on a platform without the sandbox;
// decision 0009), and Notes holds the notes that never change the status or
// the exit code (today only SY-SANDBOX, on an unsandboxed platform), so a
// Windows profile run states that it ran unsandboxed (#469). Both are null
// when the pipeline reported no sandbox line, which keeps the JSON
// byte-identical to the schema-1 baseline for such a run.
public sealed record ProfileReport(
    int SchemaVersion,
    string Status,
    int ExitCode,
    string BaseRef,
    string? BaseSha,
    int ChangedFiles,
    string ToolVersion,
    string CreatedUtc,
    IReadOnlyList<ProfileFinding> Failing,
    IReadOnlyList<ProfileFinding> Nearby,
    IReadOnlyList<ProfileBypass> Bypasses,
    IReadOnlyList<ProfileProblem> Problems,
    int UnchangedFileFindings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tool = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProfileAcceptedFinding>? Accepted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProfileExpiredVerdict>? ExpiredVerdicts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProfileFinding>? Warnings = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sandbox = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProfileProblem>? Notes = null);
