namespace Sy11a.Test.Cli;

// The affected-mode inputs ExecuteSelectedAsync passes on to the rule wiring
// (T25b-4, R-080 / R-081 / R-082). `Changes` is the changed-lines map (R-070)
// and the test-method diff (R-073); `SolutionProjectDirectories` is the
// solution's project directories (forward-slashed repo-relative), the deepest-
// owner rule the coverage rule uses (R-080). `SmallTestedProjects` is the
// transitive ProjectReference closure of every small-tier test project
// (R-082); `ProductionProjects` is the head's production projects (a *.csproj
// whose IsTestProject fact is not "true" and whose Tier is empty after
// trimming — test-support projects have a tier and are left out).
// `BuiltProjects` is the projects the build actually compiled in this run
// (every project in `graph.Projects` for AffectedKind.Full; the transitive
// DirectReferences closure of the per-project build targets for Projects),
// used by the missing-evidence SYT-RUN so unaffected production projects
// in the graph don't get a tool problem in per-project mode. Paths are
// PathHelper.NormalizeAbsolute (absolute, OS-native; `\\` folded only on
// Windows). The record is null in full mode, where there is no base to
// diff against.
internal sealed record AffectedRunInputs(
    TestChangeAnalysis Changes,
    IReadOnlyList<string> SolutionProjectDirectories,
    IReadOnlySet<string> SmallTestedProjects,
    IReadOnlySet<string> ProductionProjects,
    IReadOnlySet<string> BuiltProjects)
{
    // The inputs of the vacuity step (#1120, R-103); null when the run does not ask for it.
    public VacuityInputs? Vacuity { get; init; }

    // The graph projects the facts reader reported on (absolute, normalised). A graph project missing here is
    // unknown, neither production nor test: the vacuity step does not overlay it from the head (#1120). Null
    // reads as "none known" (fail closed).
    public IReadOnlySet<string>? ProjectsWithFacts { get; init; }
}