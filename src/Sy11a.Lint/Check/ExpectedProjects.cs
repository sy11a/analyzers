using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Lint.Check;

// The outcome of CheckPipeline.LoadExpectedProjectsAsync: either the resolved
// graph target (the single file MSBuild accepts) together with the
// expected-projects set, or the SY-GRAPH failure report for the caller to
// write. Exactly one side is set - the pipeline computes reports, it never
// writes them. Graph is the merged graph (the graph the expected set was read
// from plus the subgraphs read while walking the reference closure), so the
// caller can derive the SY-LAYOUT inputs from the very same read (the layout
// root and the direct dependents) without a second graph load; null on the
// failure paths, where no graph was read.
internal sealed record ExpectedProjects(string? GraphTarget, HashSet<string>? Expected, CheckReport? Failure, ProjectGraph? Graph)
{
    // The merged graph carries the dependents of out-of-solution projects;
    // CheckPipeline sits at its SYA0103 ceiling and may not name LayoutInputs.
    public static ExpectedProjects Loaded(string graphTarget, HashSet<string> expected, ProjectGraph graph, List<ProjectGraph> subgraphs) =>
        new(graphTarget, expected, Failure: null, LayoutInputs.Merge(graph, subgraphs));

    public static ExpectedProjects Failed(CheckReport failure) =>
        new(GraphTarget: null, Expected: null, failure, Graph: null);
}
