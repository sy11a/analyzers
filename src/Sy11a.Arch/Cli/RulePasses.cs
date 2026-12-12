using System.Collections.Immutable;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// Loads `architecture.yaml` from the repository root and runs the six SYA1xxx
// rule passes (case 0004 Shape 6–7). A missing or broken manifest is the
// SY-MANIFEST tool problem (exit 2, no findings). An evaluation failure for
// any project file (MSBuild could not parse the project or its targets) is an
// SY-LOAD tool problem: silently missing the references would let SYA1001 /
// SYA1002 produce phantom findings.
//
// Manifest loading itself is `ManifestReader.Read` (the same one `diagram`
// uses), so the two commands share one definition of "what does it mean to
// load `architecture.yaml`", one set of file-system exceptions and one error
// formatting for parse failures.
internal static class RulePasses
{
    // The earlier `Run` overload kept the rule pass context local. The
    // report sections (case 0004 R-011, R-031, R-056) need the same engine
    // (the HitRules / HitDebtTargets sets the analyzer sees) and the parsed
    // manifest: the new `RunWithContext` returns the populated context so
    // the caller can compute diagram, debt list, Ca/Ce/I/A/D, LCOM4, and
    // change coupling from one shared set of inputs.
    public static void RunWithContext(
        LoadOutcome.Ok ok,
        ProjectGraph graph,
        IProjectEvaluation referenceReader,
        HashSet<string>? allowedProjectPaths,
        string repositoryRoot,
        List<Finding> findings,
        List<ToolProblem> problems,
        out RulePassContext? context,
        CancellationToken cancellationToken)
        => Run(ok, graph, referenceReader, allowedProjectPaths, repositoryRoot, findings, problems, out context, cancellationToken);

    public static void Run(
        LoadOutcome.Ok ok,
        ProjectGraph graph,
        IProjectEvaluation referenceReader,
        HashSet<string>? allowedProjectPaths,
        string repositoryRoot,
        List<Finding> findings,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
        => Run(ok, graph, referenceReader, allowedProjectPaths, repositoryRoot, findings, problems, out _, cancellationToken);

    private static void Run(
        LoadOutcome.Ok ok,
        ProjectGraph graph,
        IProjectEvaluation referenceReader,
        HashSet<string>? allowedProjectPaths,
        string repositoryRoot,
        List<Finding> findings,
        List<ToolProblem> problems,
        out RulePassContext? context,
        CancellationToken cancellationToken)
    {
        context = null;

        ManifestLoad manifestLoad;
        try
        {
            manifestLoad = ManifestReader.Read(repositoryRoot, ok.RequirePinnedManifest());
        }
        catch (ManifestMissingException missing)
        {
            problems.Add(new ToolProblem("SY-MANIFEST", missing.Message));
            return;
        }
        catch (ManifestInvalidException invalid)
        {
            problems.Add(new ToolProblem("SY-MANIFEST", invalid.Message));
            return;
        }

        ArchitectureManifest architectureManifest = manifestLoad.Manifest;
        string manifestPath = Path.Combine(repositoryRoot, "architecture.yaml");

        if (!BuildContext(ok.Solution, graph, referenceReader, architectureManifest, manifestPath, repositoryRoot, problems, cancellationToken,
                out RulePassContext? built))
        {
            return;
        }

        context = built;

        // SYA1001, SYA1002 — only on the affected projects (`--affected`) or
        // the whole solution (`--full`); R-010. ProjectReferenceChecks
        // reads each source project's MSBuild-evaluated items, so its own
        // evaluation failures also propagate as ProjectEvaluationException.
        try
        {
            ProjectReferenceChecks.Run(context!, allowedProjectPaths, findings);
        }
        catch (ProjectEvaluationException evalFailure)
        {
            problems.Add(new ToolProblem("SY-LOAD", evalFailure.Message));
            return;
        }

        // SYA1003 — always over the whole solution (R-022); normal mode never
        // skips debt-covered components.
        NamespaceCycleChecks.Run(context!, findings, skipDebtCovered: false);

        // SYA1004 — a test project that names a repository path without
        // declaring it in its `Sy11aTestRepositoryReads` item (#1233). The
        // affected projects are the ones the run looks at, the same narrowing
        // SYA1001 and SYA1002 use: a test project that changes is affected,
        // and only a changed test project can declare a read differently.
        if (!RunRepositoryReadChecks(context!, allowedProjectPaths, findings, problems, cancellationToken))
        {
            return;
        }

        // SYA1101, SYA1102, SYA1103 — always over the whole solution (R-025).
        ManifestNamesChecks.Run(context!, findings);
    }

    // The SYA1004 pass. It reads the `Sy11aTestRepositoryReads` items of the
    // test projects through MSBuild evaluation, so an evaluation failure is a
    // `SY-LOAD` tool problem like the one of SYA1001 / SYA1002: the run stops
    // instead of reporting a test project as clean because its declaration
    // could not be read.
    private static bool RunRepositoryReadChecks(
        RulePassContext context,
        HashSet<string>? allowedProjectPaths,
        List<Finding> findings,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
    {
        try
        {
            RepositoryReadChecks.Run(context, allowedProjectPaths, findings, cancellationToken);
            return true;
        }
        catch (ProjectEvaluationException evalFailure)
        {
            problems.Add(new ToolProblem("SY-LOAD", evalFailure.Message));
            return false;
        }
    }

    // Builds the `RulePassContext` the six SYA1xxx passes need, without running
    // any of them: the `RuleEngine` bound to the manifest, the per-project
    // `ProjectData` (used assemblies, declared namespaces and type ids), the
    // solution-wide source-namespace union and the cross-namespace cycle
    // edges. A `ProjectEvaluationException` becomes a `SY-LOAD` tool problem
    // and `context` is left null. The caller passes the load's evaluation
    // (LoadedSolution.Evaluation, #1369 S2b), so the same answers feed the
    // graph build and the `ProjectReferenceChecks` call that follows.
    internal static bool BuildContext(
        LoadedSolution loaded,
        ProjectGraph graph,
        IProjectEvaluation referenceReader,
        ArchitectureManifest architectureManifest,
        string manifestPath,
        string repositoryRoot,
        List<ToolProblem> problems,
        CancellationToken cancellationToken,
        out RulePassContext? context)
    {
        context = null;
        RuleEngine engine = new(architectureManifest);
        IReadOnlyList<ProjectData> projects;
        ImmutableArray<string> sourceNamespaces;
        IReadOnlyList<ProjectEdgeUse> cycleEdges;
        try
        {
            (projects, sourceNamespaces, cycleEdges) =
                SolutionUsesGatherer.Gather(loaded, engine, cancellationToken);
        }
        catch (ProjectEvaluationException evalFailure)
        {
            problems.Add(new ToolProblem("SY-LOAD", evalFailure.Message));
            return false;
        }

        context = new RulePassContext(
            loaded,
            architectureManifest,
            manifestPath,
            repositoryRoot,
            graph,
            projects,
            sourceNamespaces,
            cycleEdges,
            engine,
            referenceReader);
        return true;
    }
}