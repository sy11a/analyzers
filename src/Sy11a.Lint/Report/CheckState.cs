using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// Bundles the per-run decisions the scanners need: where the trust roots actually live,
// whether the run has the operator's explicit opt-in to look at in-tree package files,
// whether git is available so tracked-file checks are accurate, and (M4 fix 24) the
// per-run verdicts for analyzer packages trusted through their Microsoft author
// signature. The signature verdicts are null for the failure paths that build reports
// from no projects - those have no analyzers to verify.
//
// Per M7 (T72) Evidence: the build's BuildEvidence record (the logger's output). The
// compiler/task/ErrorLog checks and the logger/SARIF cross-check both read it; the
// failure paths pass null because they short-circuit before the build runs.
//
// Per review 9 finding 9: ReportedCompilerVersions carries the per-run "Roslyn
// version already reported" set so SY-ROSLYN is named once per distinct version
// rather than once per project. Cleared on every run; lives here (not on a per-
// ProcessSarifRoot local) so 30 projects that all carry the same unknown version
// produce one SY-ROSLYN finding, not 30.
//
// Per case 0006 R-023/R-060: Inject carries the profile-mode trust input (the
// verified ResolvedPackage list and the inject globalconfig path). null outside
// profile mode so every 0001 code path stays unchanged for --full / --changed.
//
// Per issue #572: ConfigFiles carries the config-file bytes the scan-time trust
// check hashed (already decoded to lines); null when no snapshot was taken.
//
// Per SY-LAYOUT (DF-001, operator 2026-10-22): LayoutRoot is the directory of the
// solution being checked, the root the tests/-versus-production split is measured
// from, and ProjectDependents the project graph the caller read for it (key: a
// normalized full project path; value: the normalized full paths of the projects
// that reference it directly). Both are null when the caller could not supply
// them, and the layout check then does nothing rather than guessing a root.
internal sealed record CheckState(
    string RepositoryRoot,
    TrustRoots Trust,
    bool SelfPolicy,
    TrackedFiles Tracked,
    PackageSignatureTrust.Cache? SignatureTrust = null,
    BuildEvidence? Evidence = null,
    InjectPolicy? Inject = null,
    ConfigFileSnapshot? ConfigFiles = null,
    string? LayoutRoot = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? ProjectDependents = null,
    bool RequireCompileTimeHashes = false)
{
    // The Roslyn versions already reported as SY-ROSLYN in this run.
    public HashSet<string> ReportedCompilerVersions { get; } = [with(StringComparer.Ordinal)];
}
