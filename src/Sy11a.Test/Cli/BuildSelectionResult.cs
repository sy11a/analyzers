using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The result of Cli/BuildSelection.RunAsync (T25b, R-081 / R-082). A non-null
// `FailedBuild` means the build returned a non-zero exit code and the caller
// must surface SY-BUILD; `Seconds` is the wall-clock time either way.
// `EvidenceProblems` are the SY-BUILDLOG problems the reader reported for one
// or more build records; when any are present the caller fails closed (no
// tests run). The `--no-build` path (#1079) puts its SYT-RUN problems (the
// build outputs the run needs are not on disk, or the assembly on disk is
// older than the inputs it was built from) in the same list, and the
// caller fails closed the same way. `Evidence` is the empty CscEvidenceIndex
// whenever `FailedBuild` is non-null or any evidence problem was reported
// (the brief's "empty index on failure"); it carries the reader-accepted
// records otherwise. The rules consume it in CheckCommand (T25b-4,
// R-081 / R-082) via MethodRiskReport.
// `OtherConfigurations` is the deduplicated, repo-relative list of every
// non-outer build context the records captured (plan 0001
// buildlog-configuration): the report lists it; it never fails the gate.
// `SandboxRefusal` (#1369 S4-2b) is the refusal of a build step the build
// sandbox did not run (TestBuild.BuildAsync, already prefixed): the steps
// stopped there, `Evidence` is empty, and the caller reports it as
// SYT-PREFLIGHT with exit 2; null otherwise (the `--no-build` path
// included).
internal sealed record BuildSelectionResult(
    double Seconds,
    BuildResult? FailedBuild,
    IReadOnlyList<ToolProblem> EvidenceProblems,
    CscEvidenceIndex Evidence,
    IReadOnlyList<RunOtherConfiguration>? OtherConfigurations,
    string? SandboxRefusal = null);