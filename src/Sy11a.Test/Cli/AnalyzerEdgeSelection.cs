using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The analyzer-edge narrowing of `check --affected` (#1196, decision 0014
// Part A): a test project that today's selection reaches ONLY through the
// analyzer references `Directory.Build.props` adds to every self-policy
// project (`Sy11a.Analyzers.{Suppressors,TestGate,Policy,Architecture}`,
// `OutputItemType="Analyzer"` or `ReferenceOutputAssembly="false"`) is not
// selected. The build step is the check for that edge: it compiles every
// project under the changed analyzers with -warnaserror, and a test project
// can only observe an analyzer it does not reference in code through its own
// compilation.
//
// The edge is real again the day one of those analyzer projects is a source
// generator (`ISourceGenerator` / `IIncrementalGenerator`): a generator
// changes the compiled output, so the test outcome. No project of this
// repository is one today; an analyzer project that becomes one must leave
// `Directory.Build.props` as an analyzer reference or this narrowing must
// learn to keep its edge.
//
// The evidence is the `.anaedge.txt` list `sy11a-test.targets` writes per
// project evaluation (`AnalyzerEdgeReader`): the props-declared analyzer
// references that no other ProjectReference item of the project names. A
// project file that references an analyzer project itself (Sy11a.Analyzers
// packs them, a test project references Sy11a.Analyzers.Architecture as an
// assembly) keeps that edge as a real one, and so does everything behind it
// (the Lint chain behind Sy11a.Analyzers).
//
// The narrowing NARROWS today's selection; it never replaces it and never
// adds a project. It walks the run's own reference graph from the changed
// projects of today's selection, over every edge except the analyzer edges,
// and keeps the test projects of today's selection that walk reaches. Every
// unclear case keeps today's selection (the fail-safe direction: a wrong
// narrowing silently skips tests):
// - no graph or no graph run dir (the caller passed none: `mutate`);
// - a selection that is not a projects selection (full or nothing);
// - unreadable evidence, or a project the walk meets without its evidence;
// - the changed projects of today's selection do not reproduce today's
//   selection over the full graph (the graph and the selection disagree);
// - a narrowing that would leave no project, or drops none.
//
// The build is not narrowed: the build targets stay today's, so every project
// today's selection would compile is still compiled under the changed
// analyzers - that build is the check this narrowing relies on.
//
// The report names each dropped project and the analyzer project it was
// reached through, one line each, so a reviewer sees what the run did not
// cover. The lines ride along on the selection's note, after the
// policy-only line when both narrowings apply.
//
// `Apply` is the one production entry point: the run's selection step names
// no other type for the narrowing (the command that selects the test
// projects sits at the SYA0103 coupling ceiling).
internal static class AnalyzerEdgeSelection
{
    public static AffectedTestSelection Apply(
        AffectedTestSelection today,
        AffectedSelection selection,
        ProjectGraph? graph,
        string? graphDirectory)
    {
        ArgumentNullException.ThrowIfNull(today);
        ArgumentNullException.ThrowIfNull(selection);

        if (graph is null || graphDirectory is null
            || selection.Kind is not AffectedKind.Projects
            || today.TestProjects.Count is 0)
        {
            return today;
        }

        IReadOnlyDictionary<string, IReadOnlySet<string>>? edges = AnalyzerEdgeReader.Read(graphDirectory);
        return edges is null ? today : Narrow(today, selection, graph, edges);
    }

    // Today's selection without the test projects reached only through an
    // analyzer edge, or today's selection unchanged on any unclear evidence
    // (see the type comment).
    public static AffectedTestSelection Narrow(
        AffectedTestSelection today,
        AffectedSelection selection,
        ProjectGraph graph,
        IReadOnlyDictionary<string, IReadOnlySet<string>> analyzerEdges)
    {
        ArgumentNullException.ThrowIfNull(today);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(analyzerEdges);

        if (selection.Kind is not AffectedKind.Projects || today.TestProjects.Count is 0)
        {
            return today;
        }

        Dictionary<string, IReadOnlySet<string>> edges = [with(StringComparer.Ordinal)];
        foreach ((string project, IReadOnlySet<string> references) in analyzerEdges)
        {
            edges[Key(project)] = references.Select(reference => Key(reference)).ToHashSet(StringComparer.Ordinal);
        }

        List<string> seeds = [.. selection.Projects
            .Where(project => project.Reason is SelectionReason.Changed)
            .Select(project => Key(project.FullPath))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),];
        if (seeds.Count is 0 || !ReproducesSelection(seeds, selection, graph))
        {
            return today;
        }

        HashSet<string>? reachable = ReachableWithoutAnalyzerEdges(seeds, graph, edges);
        return reachable is null ? today : KeepReachable(today, reachable, graph);
    }

    // Today's selection kept to the reachable test projects, with one report
    // line per dropped project; today's selection when that keeps every
    // project or none, or a dropped project has no analyzer route to name.
    private static AffectedTestSelection KeepReachable(
        AffectedTestSelection today,
        HashSet<string> reachable,
        ProjectGraph graph)
    {
        List<TestProject> kept = [.. today.TestProjects.Where(project => reachable.Contains(Key(project.ProjectPath)))];
        List<TestProject> dropped = [.. today.TestProjects.Where(project => !reachable.Contains(Key(project.ProjectPath)))];
        if (kept.Count is 0 || dropped.Count is 0)
        {
            return today;
        }

        Dictionary<string, string> throughAnalyzer = AnalyzerOfDroppedProjects(reachable, graph);
        List<string> lines = [];
        foreach (TestProject project in dropped)
        {
            if (!throughAnalyzer.TryGetValue(Key(project.ProjectPath), out string? analyzer))
            {
                return today;
            }

            lines.Add(ReportLine(project.Name, analyzer));
        }

        HashSet<string> keptNames = new(kept.Select(project => project.Name), StringComparer.Ordinal);
        IReadOnlyList<RunProject> runProjects =
            [.. today.SelectedRunProjects.Where(run => keptNames.Contains(run.Name))];

        // The build of TODAY's selection: the build is the check for the
        // dropped projects (the `PolicyOnlySelection.Narrow` handling).
        List<string>? buildTargets = null;
        if (today.PerProjectBuildTargets is { } targets)
        {
            buildTargets = [.. targets];
        }

        return new AffectedTestSelection(kept, runProjects, today.FullReason, buildTargets)
        {
            PolicyOnlyNote = (today.PolicyOnlyNote ?? string.Empty) + ReportLines(lines),
        };
    }

    // The report line of one dropped project.
    public static string ReportLine(string projectName, string analyzerProjectName)
    {
        ArgumentNullException.ThrowIfNull(projectName);
        ArgumentNullException.ThrowIfNull(analyzerProjectName);

        return $"analyzer-edge only: {projectName} (reached only through Directory.Build.props analyzer reference {analyzerProjectName})";
    }

    private static string ReportLines(List<string> lines)
    {
        StringBuilder sb = new();
        _ = sb.AppendLine();
        foreach (string line in lines)
        {
            _ = sb.AppendLine(line);
        }

        return sb.ToString();
    }

    // Does the full graph walked from the changed projects give today's
    // selection back (the `AffectedSelector` closure: every dependent, kept
    // when the graph contains it)? If not, the seeds are not the ones the
    // selection came from, and the narrowing cannot tell how a project was
    // reached.
    private static bool ReproducesSelection(List<string> seeds, AffectedSelection selection, ProjectGraph graph)
    {
        HashSet<string> closure = new(seeds, StringComparer.Ordinal);
        Queue<string> queue = new(seeds);
        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            foreach (string dependent in graph.DirectDependents(current))
            {
                string key = Key(dependent);
                if (closure.Add(key))
                {
                    queue.Enqueue(key);
                }
            }
        }

        HashSet<string> contained = new(closure.Where(project => graph.Contains(project)), StringComparer.Ordinal);
        return contained.SetEquals(selection.Projects.Select(project => Key(project.FullPath)));
    }

    // The projects reached from the changed projects over every edge except
    // an analyzer edge, or null when the walk meets a dependent without its
    // evidence (the narrowing cannot tell whether its edge is real).
    private static HashSet<string>? ReachableWithoutAnalyzerEdges(
        List<string> seeds,
        ProjectGraph graph,
        Dictionary<string, IReadOnlySet<string>> edges)
    {
        HashSet<string> reachable = new(seeds, StringComparer.Ordinal);
        Queue<string> queue = new(seeds);
        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            foreach (string dependent in graph.DirectDependents(current))
            {
                string key = Key(dependent);
                if (!edges.TryGetValue(key, out IReadOnlySet<string>? analyzerReferences))
                {
                    return null;
                }

                if (!analyzerReferences.Contains(current) && reachable.Add(key))
                {
                    queue.Enqueue(key);
                }
            }
        }

        return reachable;
    }

    // For every project outside the reachable set that the full graph reaches
    // from it: the name of the analyzer project its route left the reachable
    // set through (the first one on a shortest route, in ordinal order).
    private static Dictionary<string, string> AnalyzerOfDroppedProjects(HashSet<string> reachable, ProjectGraph graph)
    {
        Dictionary<string, string> analyzerOf = [with(StringComparer.Ordinal)];
        HashSet<string> seen = new(reachable, StringComparer.Ordinal);
        Queue<string> queue = new(reachable.Order(StringComparer.Ordinal));
        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            string analyzer = analyzerOf.TryGetValue(current, out string? inherited)
                ? inherited
                : Path.GetFileNameWithoutExtension(current);
            foreach (string dependent in graph.DirectDependents(current))
            {
                string key = Key(dependent);
                if (seen.Add(key))
                {
                    analyzerOf[key] = analyzer;
                    queue.Enqueue(key);
                }
            }
        }

        return analyzerOf;
    }

    private static string Key(string path) => ProcessHelpers.NormalizePath(path);
}
