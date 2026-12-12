using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// The walk for `check --changed --workspace`: the changed `.cs` files
// of the working-tree change are walked (R-052 / R-053) for the use
// decisions (SYA0001 / SYA0002 / SYA0005), and a separate R-054 pass
// runs over the loaded solution's `ProjectReference`s when the change
// touches a project file or a `Directory.Build.*` file (its own checks
// are skipped otherwise). Only the
// changed `.cs` files are walked per use, each matched by full path
// against the loaded projects' SyntaxTrees (case as the platform's
// file system); a file in no project is skipped (no project means no
// semantic model means no judgement). The decisions use
// `RuleEngine.Decide(..., reportDebtOnly: true)`.
//
// SYA1003 (case 0006 R-052) runs in profile mode too. The walk builds one
// `RulePassContext` per run (`ArchProfileProjectReferences.TryBuildContext`)
// and hands it to both the R-054 pass and `NamespaceCycleChecks`, which runs
// with `skipDebtCovered: true`: a cycle with at least one internal edge not
// covered by debt is a finding whatever lines the change touches, a fully
// covered cycle is never reported. Cycle findings are judged on the whole
// component, so they join the symbol-wide failing findings and bypass the
// changed-line test. A context-build failure (SY-LOAD) is reported once and
// both passes are skipped.
//
// SYA0005 (R-052, S-5) needs a per-file base set: each file with at least
// one debt-only candidate has its base text read through GitChanges and
// walked in the head compilation with the head syntax tree swapped for
// the base tree; debt-only edges collected from the walk are the keys of
// the set the new uses are compared against. A new file's set is empty,
// so every debt-only use there is SYA0005 ("held to the rules without its
// debt edges"); a candidate passes when any of its debt edges is in the base set,
// and is SYA0005 only when none is.
//
// SYA0101 / SYA0102 / SYA0103 / SYA0104 / SYA0107 (R-060 to R-063) judge
// the metric no-growth on touched symbols. The metric pass and the SYA0005
// pass share the same per-file memoised loader, so `ArchProfileBaseTree.LoadAsync`
// runs at most once per file.
internal static class ArchProfileWalk
{
    public static async Task<ArchProfileWalkResult> WalkAsync(
        LoadCommandResult.Ready ready,
        WorkingTreeChange change,
        string repositoryRoot,
        CancellationToken ct)
    {
        List<ProfileFinding> findings = [];
        List<ProfileFinding> symbolWideFailing = [];
        List<ProfileFinding> symbolWideNearby = [];
        List<ProfileProblem> problems = [];

        // The boundary of the repository, computed once for the run: the
        // depth of inheritance stops at the first base from outside the
        // repository, the rule the analyzer applies.
        RepositoryBoundaryScope boundary = RepositoryBoundaryScope.Of(repositoryRoot);

        Dictionary<string, (LoadedProject Project, SyntaxTree Tree)> index = BuildTreeIndex(ready.Loaded.Projects);
        RuleEngine engine = new(ready.Manifest);

        FileWalk walk = new(change, repositoryRoot, boundary, index, engine, findings, symbolWideFailing, symbolWideNearby, problems);

        await WalkChangedFilesAsync(walk, ct).ConfigureAwait(false);

        // One `RulePassContext` per run: the R-054 project-reference pass and
        // SYA1003 (R-052) read the same context, so it is built once here and
        // handed to both. A build failure (SY-LOAD) is reported once and both
        // passes are skipped.
        IProjectEvaluation referenceReader = ready.Loaded.Evaluation;
        if (!ArchProfileProjectReferences.TryBuildContext(ready, referenceReader, repositoryRoot, problems, ct, out RulePassContext? context))
        {
            return new ArchProfileWalkResult(findings, symbolWideFailing, symbolWideNearby, problems);
        }

        // R-054: a `ProjectReference` whose XML location sits on a changed
        // line of a project file or of a `Directory.Build.props` / `targets`
        // is judged as SYA1001 / SYA1002. The pass is a no-op when the change
        // touches no project file, so a pure-C# change never pays for the
        // pass's own checks.
        (List<ProfileFinding> sya1Findings, List<ProfileProblem> sya1Problems) =
            ArchProfileProjectReferences.Run(change, context!);
        findings.AddRange(sya1Findings);
        problems.AddRange(sya1Problems);

        // R-052: SYA1003 runs in profile mode with `skipDebtCovered: true` -
        // a cycle with at least one internal edge not covered by debt fails
        // whatever lines the change touches, a fully covered cycle is never
        // reported. Cycle findings are judged on the whole component, not on
        // lines, so they ride with the symbol-wide failing findings and
        // bypass the changed-line test like the metric findings.
        List<Finding> cycleFindings = [];
        NamespaceCycleChecks.Run(context!, cycleFindings, skipDebtCovered: true);
        foreach (Finding cycleFinding in cycleFindings)
        {
            symbolWideFailing.Add(ArchProfileProjectReferences.ToProfileFinding(cycleFinding));
        }

        return new ArchProfileWalkResult(findings, symbolWideFailing, symbolWideNearby, problems);
    }

    // One index of every SyntaxTree the loaded projects compiled, keyed
    // by full path with the OS's case rule (case-sensitive on Linux and
    // macOS, case-insensitive on Windows - exactly what the file system
    // already says). When two projects compile the same file the first
    // project in `Projects` order wins; a later project that links the
    // same source is skipped here.
    private static Dictionary<string, (LoadedProject Project, SyntaxTree Tree)> BuildTreeIndex(IReadOnlyList<LoadedProject> projects)
    {
        StringComparer fileComparer = FileSystemPathComparer();
        Dictionary<string, (LoadedProject Project, SyntaxTree Tree)> index = [with(fileComparer)];
        foreach (LoadedProject project in projects)
        {
            foreach (SyntaxTree tree in project.Compilation.SyntaxTrees)
            {
                if (string.IsNullOrEmpty(tree.FilePath))
                {
                    continue;
                }

                _ = index.TryAdd(tree.FilePath, (project, tree));
            }
        }

        return index;
    }

    private static async Task WalkChangedFilesAsync(FileWalk walk, CancellationToken ct)
    {
        List<CandidateFile> candidateFiles = [];
        foreach (string normalisedPath in walk.Change.Lines.Files.Keys.Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            CandidateFile? candidate = await TryProcessFileAsync(
                normalisedPath,
                walk,
                ct).ConfigureAwait(false);

            if (candidate is not null)
            {
                candidateFiles.Add(candidate);
            }
        }

        // Per-file base set is only computed for files that produced at
        // least one debt-only candidate in the head (R-052): files without
        // candidates never raise SYA0005, so reading their base text is a
        // cost with no finding behind it. The metric pass already shared
        // the loader, so the SYA0005 call reuses the cached load.
        await EmitDebtEdgeFindingsAsync(candidateFiles, walk.Engine, walk.Findings, walk.Change.BaseRef, ct).ConfigureAwait(false);
    }

    // The per-file work: index lookup, compile-error check, the use walk
    // (SYA0001 / SYA0002 / debt-only candidates), and the metric no-growth
    // judgement (SYA0101 / SYA0107 / SYA0102 / SYA0103 / SYA0104). Returns
    // a CandidateFile when the file produced at least one debt-only
    // candidate (so the SYA0005 pass below knows to load its base set),
    // null otherwise. The base loader is shared between this method's
    // metric pass and the SYA0005 pass that runs afterwards.
    private static async Task<CandidateFile?> TryProcessFileAsync(
        string normalisedPath,
        FileWalk walk,
        CancellationToken ct)
    {
        if (!normalisedPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // The change's paths are repository-relative (git's raw form);
        // the syntax-tree index is keyed by absolute FilePaths, so resolve
        // against the repository root before both the disk check and the
        // index lookup. GetFullPath also flips the '/' separators to the
        // platform's, so the key matches `tree.FilePath` on Windows too.
        string diskPath = Path.GetFullPath(Path.Combine(walk.RepositoryRoot, walk.Change.Lines.GetDiskPath(normalisedPath)));
        if (!File.Exists(diskPath))
        {
            return null;
        }

        if (!walk.Index.TryGetValue(diskPath, out (LoadedProject Project, SyntaxTree Tree) entry))
        {
            return null;
        }

        SemanticModel model = entry.Project.Compilation.GetSemanticModel(entry.Tree);
        ImmutableArray<Diagnostic> compileErrors = CollectCompileErrors(model, entry.Tree, ct);
        if (!compileErrors.IsEmpty)
        {
            walk.Problems.Add(BuildNotBuiltProblem(normalisedPath, compileErrors));
            return null;
        }

        // The base loader is memoised per file: the metric pass and the
        // SYA0005 pass share it, so `ArchProfileBaseTree.LoadAsync`
        // runs at most once per file (R-060 / R-061).
        PerFileBaseLoader baseLoader = new(entry.Project, entry.Tree, walk.RepositoryRoot, walk.Change, normalisedPath);

        List<ArchProfileUseJudger.DebtOnlyCandidate> fileCandidates = [];
        ArchProfileUseJudger.WalkAndJudge(entry.Tree, model, walk.Engine, normalisedPath, walk.Findings, fileCandidates, ct);

        // Metric no-growth on the head side. The judge itself decides
        // whether to load the base (it does so only when at least one
        // method-like declaration was touched by the change).
        await ArchProfileMetrics.JudgeAsync(
            normalisedPath,
            entry.Tree,
            model,
            baseLoader,
            walk.Change,
            walk.SymbolWideFailing,
            walk.SymbolWideNearby,
            walk.Boundary,
            ct).ConfigureAwait(false);

        return fileCandidates.Count > 0
            ? new CandidateFile(normalisedPath, entry, fileCandidates, baseLoader)
            : null;
    }

    // For each file with at least one debt-only candidate, walk the base
    // tree with the same RuleEngine (`reportDebtOnly: true`), collect the
    // keys of the debt-only decisions, and turn candidates none of whose
    // debt edges is in the base set into SYA0005 findings. The message
    // names the FIRST debt edge in `decision.DebtEdges` (manifest order):
    // a single use produces at most one finding, and the edge the message
    // cites is the one the manifest wrote first.
    private static async Task EmitDebtEdgeFindingsAsync(
        List<CandidateFile> files,
        RuleEngine engine,
        List<ProfileFinding> findings,
        string baseRef,
        CancellationToken ct)
    {
        foreach (CandidateFile file in files)
        {
            ct.ThrowIfCancellationRequested();
            HashSet<ArchProfileDebtEdges.DebtEdgeKey> baseSet = await ArchProfileDebtEdges.ComputeBaseSetAsync(
                file.Loader,
                engine,
                ct).ConfigureAwait(false);

            foreach (ArchProfileUseJudger.DebtOnlyCandidate candidate in file.Candidates)
            {
                if (UsedAtBase(candidate.Edges, baseSet))
                {
                    continue;
                }

                findings.Add(BuildDebtFinding(candidate, candidate.Edges[0], baseRef));
            }
        }
    }

    // Walks the candidate's debt edges in the order RuleEngine built them
    // (the manifest order); returns true when at least one of their keys is
    // in the base set (the candidate passes R-052), false when none is (the
    // candidate falls to SYA0005).
    private static bool UsedAtBase(ImmutableArray<DebtEdge> edges, HashSet<ArchProfileDebtEdges.DebtEdgeKey> baseSet)
    {
        foreach (DebtEdge edge in edges)
        {
            ArchProfileDebtEdges.DebtEdgeKey key = new(edge.Rule.From, edge.Target.TargetAsWritten());
            if (baseSet.Contains(key))
            {
                return true;
            }
        }

        return false;
    }

    // Error-level `CS<digits>` diagnostics in this tree mean its uses
    // may not bind: SY-NOTBUILT (plan point 8). A diagnostic whose
    // SourceTree is null (e.g. a project-level config error) is ignored
    // because it cannot be tied to a changed file.
    private static ImmutableArray<Diagnostic> CollectCompileErrors(SemanticModel model, SyntaxTree tree, CancellationToken ct)
    {
        ImmutableArray<Diagnostic>.Builder errors = ImmutableArray.CreateBuilder<Diagnostic>();
        foreach (Diagnostic diagnostic in model.GetDiagnostics(span: null, ct))
        {
            if (diagnostic.Severity is not DiagnosticSeverity.Error)
            {
                continue;
            }

            if (diagnostic.Location.SourceTree is not SyntaxTree sourceTree || !sourceTree.Equals(tree))
            {
                continue;
            }

            string id = diagnostic.Id;
            if (id.Length > 2 && id.StartsWith("CS", StringComparison.Ordinal) && char.IsDigit(id[2]))
            {
                errors.Add(diagnostic);
            }
        }

        return errors.ToImmutable();
    }

    // One SY-NOTBUILT per changed file with compile errors: the file
    // path plus the deduplicated, sorted CS codes. The codes are sorted
    // ordinal so the message is deterministic across runs.
    private static ProfileProblem BuildNotBuiltProblem(string normalisedPath, ImmutableArray<Diagnostic> errors)
    {
        string codes = string.Join(", ", errors
            .Select(static d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal));
        return new ProfileProblem("SY-NOTBUILT", $"{normalisedPath} has build errors ({codes}); analysis incomplete");
    }

    private static ProfileFinding BuildDebtFinding(ArchProfileUseJudger.DebtOnlyCandidate candidate, DebtEdge edge, string baseRef)
    {
        LinePosition start = candidate.Use.Location.GetLineSpan().StartLinePosition;
        LinePosition end = candidate.Use.Location.GetLineSpan().EndLinePosition;
        return new ProfileFinding(
            RuleId: "SYA0005",
            Level: "error",
            Message: UseMessages.DebtEdgeNotUsedAtBase(candidate.Use, edge, baseRef),
            Path: candidate.Path,
            StartLine: start.Line + 1,
            StartColumn: start.Character + 1,
            EndLine: end.Line + 1,
            EndColumn: end.Character + 1);
    }

    private static StringComparer FileSystemPathComparer()
        => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // The run state every changed file is walked with: the change and the
    // repository it belongs to, the boundary scope, the index of the
    // loaded projects' syntax trees, the rule engine, and the lists the
    // walk collects its findings and problems into. One instance is
    // built per run and handed to every file of the walk.
    private sealed record FileWalk(
        WorkingTreeChange Change,
        string RepositoryRoot,
        RepositoryBoundaryScope Boundary,
        Dictionary<string, (LoadedProject Project, SyntaxTree Tree)> Index,
        RuleEngine Engine,
        List<ProfileFinding> Findings,
        List<ProfileFinding> SymbolWideFailing,
        List<ProfileFinding> SymbolWideNearby,
        List<ProfileProblem> Problems);

    // One changed file that the head walk produced at least one debt-only
    // candidate for. `Candidates` owns this file's debt-only uses: the
    // base-set pass loops over it directly, no shared list of ranges.
    // `Loader` is the per-file memoised base loader shared with the
    // SYA0101 / SYA0107 metric judgement, so the base text is read at
    // most once per file.
    private sealed record CandidateFile(
        string Path,
        (LoadedProject Project, SyntaxTree Tree) Entry,
        List<ArchProfileUseJudger.DebtOnlyCandidate> Candidates,
        PerFileBaseLoader Loader);

    // Memoised loader for one file's base text. The first call to
    // `LoadAsync` calls `ArchProfileBaseTree.LoadAsync`; subsequent calls
    // return the cached value. The walk shares one instance per file
    // between the SYA0005 pass and the metric no-growth judgement, so
    // the base is read at most once per file. It is the production
    // implementation of `IBaseTreeSource`: the passes that need the
    // base take it as that interface and call it directly.
    internal sealed class PerFileBaseLoader : IBaseTreeSource
    {
        private readonly LoadedProject _project;
        private readonly SyntaxTree _headTree;
        private readonly string _repositoryRoot;
        private readonly WorkingTreeChange _change;
        private readonly string _normalisedPath;

        private (SyntaxTree Tree, SemanticModel Model)? _loadedResult;
        private bool _attempted;

        public PerFileBaseLoader(
            LoadedProject project,
            SyntaxTree headTree,
            string repositoryRoot,
            WorkingTreeChange change,
            string normalisedPath)
        {
            _project = project;
            _headTree = headTree;
            _repositoryRoot = repositoryRoot;
            _change = change;
            _normalisedPath = normalisedPath;
        }

        public async Task<(SyntaxTree Tree, SemanticModel Model)?> LoadAsync(CancellationToken ct)
        {
            if (_attempted)
            {
                return _loadedResult;
            }

            _loadedResult = await ArchProfileBaseTree.LoadAsync(
                _project,
                _headTree,
                _repositoryRoot,
                _change,
                _normalisedPath,
                ct).ConfigureAwait(false);
            _attempted = true;
            return _loadedResult;
        }
    }
}
