using System.Collections.Immutable;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// Everything the six SYA1xxx rule passes need. Built once per `check` run; the
// passes read what they need and add their findings.
internal sealed class RulePassContext
{
    public RulePassContext(
        LoadedSolution loaded,
        ArchitectureManifest manifest,
        string manifestPath,
        string repositoryRoot,
        ProjectGraph graph,
        IReadOnlyList<ProjectData> projects,
        ImmutableArray<string> sourceNamespaces,
        IReadOnlyList<ProjectEdgeUse> cycleEdges,
        RuleEngine engine,
        IProjectEvaluation referenceReader)
    {
        Loaded = loaded;
        Manifest = manifest;
        ManifestPath = manifestPath;
        RepositoryRoot = repositoryRoot;
        Graph = graph;
        Projects = projects;
        SourceNamespaces = sourceNamespaces;
        CycleEdges = cycleEdges;
        Engine = engine;
        ReferenceReader = referenceReader;
    }

    public LoadedSolution Loaded { get; }

    public ArchitectureManifest Manifest { get; }

    public string ManifestPath { get; }

    // The repository root the manifest lives under. Used by the rule passes to
    // turn their absolute paths into repo-relative ones for the report — the
    // same shape `sy11a-test` writes into `Finding.Path`.
    public string RepositoryRoot { get; }

    public ProjectGraph Graph { get; }

    public IReadOnlyList<ProjectData> Projects { get; }

    // The union of declared namespaces (namespace declarations and the containing
    // namespace of every declared type, the global namespace included as "")
    // and the source namespaces of uses, for every non-test, non-generated
    // tree in the solution. Used by SYA1101 to detect patterns that match
    // nothing.
    public ImmutableArray<string> SourceNamespaces { get; }

    // Cross-namespace edges of all non-test projects, non-generated trees only —
    // the same shape UseCollector records, annotated with the owning project's
    // assembly name. Used by SYA1003 (Tarjan) over the whole solution and by
    // SYA1102/SYA1103 to decide whether every use was allowed.
    public IReadOnlyList<ProjectEdgeUse> CycleEdges { get; }

    // The single RuleEngine instance shared by every pass; Decide fills HitRules and
    // HitDebtTargets in place. Same-namespace uses count as uses here (unlike the
    // edge list UseCollector records), so the cycle edge list above is augmented.
    public RuleEngine Engine { get; }

    // Per-run project evaluation (#1369 S2b: the recorded evaluation of the
    // load result, LoadedSolution.Evaluation; the load child evaluated each
    // project once). `CheckProjectGraphBuilder` and `LocateReference` both
    // read through it.
    public IProjectEvaluation ReferenceReader { get; }
}