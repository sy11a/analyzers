using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Gate.Verdicts;

// The per-project compilations the profile verdict pass needs (case 0006
// step 7 T3 part 1). The lint produces a list of `CscInvocation` from the
// build logger's BuildEvidence (the IsCsprojProject / FindCscTask /
// empty-command-line / compiler-stripping rules live in the lint because
// the SY-EVIDENCE problems are lint-specific), then calls `BuildAsync`
// here. Each invocation becomes one `CSharpCompilation`, parsed from its
// Csc command line so the inputs (sources, references, defines, language
// version, options) match the build's own. Arch already has the head
// compilations (its `LoadedProject`s), so it calls `FromCompilations`
// instead. The verdict pass walks these compilations through
// `SymbolIdentity.KeyAt` so a finding's location resolves to the member a
// verdict covers.
//
// The Roslyn types (`Compilation`, `SyntaxTree`, `ISymbol`) stay confined to
// this assembly: lint sees only the Roslyn-free surface (`BuildAsync`,
// `FromCompilations`, `Problems`, `KeyAt`, `CheckAll`, `ScanSuppressions`,
// `ProjectsOf`, `LanguageVersions`). `All` stays public because the lint
// tests (and any other GateVerdicts consumer's tests) call
// `VerdictCheck.CheckAll(entries, compilations.All, owns)` directly; lint
// production code does not.
//
// A `VerdictCompilations` is built once per profile run that needs the
// verdict pass or the R-083 suppression scan (a run with at least one
// owned verdict, a failing finding in a `.cs` file whose symbol-key can
// be copied into `verdicts.proposed.yaml`, or at least one changed `.cs`
// file). A Csc invocation whose command line did not parse is a
// `VerdictProblem` (lint turns it into a `SY-EVIDENCE` profile problem
// and the existing problems-win rule routes the run to exit 2); an
// invocation that parses but has no sources still produces an empty
// compilation and is not a problem — the verdict pass cannot cover it,
// but neither can the other evidence. `FromCompilations` has no
// `Problems` (every compilation came from MSBuildWorkspace, with no
// parsing step that can fail).
//
// The constructor is private and the class is sealed. The two entry
// points are `BuildAsync` (lint, parses Csc command lines) and
// `FromCompilations` (arch, takes already-built compilations). Neither
// caller subclasses nor wraps a `VerdictCompilations`; both read the
// Roslyn-free surface (`KeyAt`, `CheckAll`).
//
// `BuildAsync` reads each source file exactly once (case 0006 step 7 T3
// part 1 close): the same file listed in several compilations (target
// frameworks of a multi-targeted project, sibling projects that share a
// `<Compile Include="...">`) hits the disk once and the resulting
// `SourceText` is reused across every compilation that includes the
// file, every `KeyAt` lookup, every `BodyHash` computation, and the
// suppression scan (T3) that walks the changed `.cs` files. The cache
// lives in `sourceCache` (the local in `BuildAsync`) for the duration of
// one `BuildAsync` call only — every run is a fresh read of the head's
// working tree, and the cache is the place a TOCTOU swap of a source
// between the verdict read and the compilation read would otherwise let
// a verdict survive an edit. `FromCompilations` does not own this
// cache: each project (and each target framework of a multi-targeted
// project) supplies its own documents and trees, and the per-compilation
// `path -> SyntaxTree` index `IndexTreesForCompilation` builds keys off
// `SyntaxTree.FilePath` (normalised) so the same file listed by two
// compilations of one project is read from two distinct trees (Roslyn
// does not share trees across compilations the way MSBuildWorkspace
// does in its in-memory model).
public sealed class VerdictCompilations
{
    private readonly string _repositoryRoot;
    private readonly List<Compilation> _compilations;
    private readonly List<string> _projectNames; // parallel to _compilations: file name without extension
    private readonly List<string> _targetFrameworks; // parallel to _compilations: TFM the Csc invocation recorded (e.g. "net10.0")
    private readonly List<string> _languageVersions; // parallel to _compilations: the effective C# version, read from the Csc command line when there is one
    private readonly List<Dictionary<string, SyntaxTree>> _treesByPath; // parallel: per-compilation path -> tree, PathComparison comparer
    private readonly List<VerdictProblem> _problems;

    // The gate's only constructor, called from `BuildAsync`. Private so no
    // caller (not a subclass in this assembly, not a test in another, not a
    // future wrapping type in the lint) can build a `VerdictCompilations`
    // without going through the parse + compile pass.
    private VerdictCompilations(
        string repositoryRoot,
        IReadOnlyList<Compilation> compilations,
        IReadOnlyList<(string ProjectName, string TargetFramework, string LanguageVersion)> projectContexts,
        IReadOnlyList<Dictionary<string, SyntaxTree>> treesByPath,
        IReadOnlyList<VerdictProblem> problems)
    {
        _repositoryRoot = repositoryRoot;
        _compilations = [.. compilations];
        _projectNames = [.. projectContexts.Select(static c => c.ProjectName)];
        _targetFrameworks = [.. projectContexts.Select(static c => c.TargetFramework)];
        _languageVersions = [.. projectContexts.Select(static c => c.LanguageVersion)];
        _treesByPath = [.. treesByPath];
        _problems = [.. problems];
    }

    // Per-invocation failures BuildAsync recorded (Csc command lines that
    // did not parse). Lint maps these to its own SY-EVIDENCE profile
    // problems with the same message text.
    public IReadOnlyList<VerdictProblem> Problems => _problems;

    // The list of compilations, one per parsed Csc invocation. Public so
    // `Sy11a.Lint.Tests` (and any other GateVerdicts consumer's tests) can
    // keep calling `VerdictCheck.CheckAll(entries, compilations.All, owns)`
    // directly; lint production code never reads this property — the
    // verdict pass goes through `CheckAll(entries, owns)` instead.
    public IReadOnlyList<Compilation> All => _compilations;

    // Whether the built compilations carry metadata references. The mode
    // is named at every call, so the caller that needs no symbol cannot
    // pick the mode that opens every reference file by accident.
    public enum ReferenceMode
    {
        // Build every metadata reference the Csc command line names: the
        // verdict pass resolves its symbol keys against them.
        Load,

        // Create no metadata reference at all, so no reference path is
        // probed or opened.
        Skip,
    }

    // Build the per-project compilations from the lint-produced
    // `CscInvocation` list. The `repositoryRoot` normalises the
    // per-finding relative paths the same way the report uses
    // (`Path.GetFullPath` + `\\`→`/`); `CSharpCommandLineParser` parses
    // each invocation's arguments with the `baseDirectory` as base;
    // sources are read with `parsed.Encoding ?? UTF8` (Roslyn's parser
    // needs the same encoding the compiler would have used, or it will
    // fail on non-ASCII source files); references are read with
    // `File.Exists` gating so a missing reference does not throw. A
    // parse exception on one invocation becomes a `VerdictProblem` and
    // the compilation is skipped (not added to the list); a missing
    // Csc command line, an unknown compiler invocation, a missing
    // Csc task, or a non-csproj project is the lint's responsibility
    // and is filtered out before this method is called.
    //
    // The per-source `SourceText` cache lives for the duration of this
    // call only: a fresh run starts with an empty cache and a fresh
    // read of every file the compilations name.
    //
    // `referenceMode` names the one difference the two callers have. The
    // verdict pass (`ReferenceMode.Load`) needs the symbols its symbol
    // keys resolve against, so every metadata reference the Csc command
    // line names is built. The census (`ReferenceMode.Skip`, #494 item 2)
    // reads each project's language version from its command line and
    // counts syntax only, so it creates no metadata reference at all and
    // no reference path is probed or opened; the result answers
    // `LanguageVersions` and `All` (trees) and is not for the verdict
    // pass, whose symbol keys need the references.
    public static async Task<VerdictCompilations> BuildAsync(
        IReadOnlyList<CscInvocation> invocations, string repositoryRoot, ReferenceMode referenceMode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invocations);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string rootFullPath = Path.GetFullPath(repositoryRoot).Replace('\\', '/');
        Dictionary<string, SourceText> sourceCache = [with(PathStringComparer)];
        List<Compilation> compilations = [];
        List<(string ProjectName, string TargetFramework, string LanguageVersion)> projectContexts = [];
        List<Dictionary<string, SyntaxTree>> treesByPath = [];
        List<VerdictProblem> problems = [];

        foreach (CscInvocation invocation in invocations)
        {
            ct.ThrowIfCancellationRequested();
            ProjectCompilation? result = await TryBuildOneAsync(invocation, problems, sourceCache, referenceMode, ct).ConfigureAwait(false);
            if (result is null)
            {
                continue;
            }

            compilations.Add(result.Compilation);
            projectContexts.Add((invocation.ProjectName, invocation.TargetFramework, result.LanguageVersion));
            treesByPath.Add(result.TreesByPath);
        }

        return new VerdictCompilations(rootFullPath, compilations, projectContexts, treesByPath, problems);
    }

    // Build a `VerdictCompilations` from compilations the caller already has
    // (case 0006 step 7 T4): arch's profile mode runs MSBuildWorkspace over
    // the solution in `gate.json` and reads its head compilations straight
    // off the `LoadedProject`s. There is no Csc command line to parse, so
    // `Problems` stays empty and the per-source `SourceText` cache
    // `BuildAsync` owns is not needed. `FromCompilations` uses the trees
    // the caller's compilations hold: each project's compilation comes
    // with its own documents and trees, and the hash (`BodyHash`), the
    // lookup (`KeyAt`), and the walk (`ScanSuppressions`, `ProjectsOf`)
    // all read those same trees. If the same file appears with different
    // content across two compilations of one project, the fail-closed
    // `CheckAcrossProjects` (`CheckAll`) will surface the disagreement
    // as a `Changed` state - the verdict cannot quietly survive a
    // difference the caller's compilations treat as in scope.
    //
    // Each compilation is still indexed by its own normalised absolute
    // paths so `KeyAt`, `CheckAll`, `ScanSuppressions`, and `ProjectsOf`
    // behave the same way they do after `BuildAsync`: the same
    // `PathStringComparer`, the same `'\\'` to `'/'` normalisation, the
    // same skip for an empty `FilePath`.
    //
    // This is the only public entry point for callers that already hold
    // compilations; every such caller goes through this method and never
    // through `BuildAsync` or the private constructor. The list order of
    // `projects` is preserved as the per-compilation order, exactly as
    // `BuildAsync` preserves the order of its `invocations` list.
    public static VerdictCompilations FromCompilations(
        IReadOnlyList<VerdictProjectCompilation> projects, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string rootFullPath = Path.GetFullPath(repositoryRoot).Replace('\\', '/');
        List<Compilation> compilations = [with(projects.Count)];
        List<(string ProjectName, string TargetFramework, string LanguageVersion)> projectContexts = [with(projects.Count)];
        List<Dictionary<string, SyntaxTree>> treesByPath = [with(projects.Count)];

        foreach (VerdictProjectCompilation entry in projects)
        {
            compilations.Add(entry.Compilation);
            projectContexts.Add((entry.ProjectName, entry.TargetFramework, ((CSharpCompilation)entry.Compilation).LanguageVersion.ToDisplayString()));
            treesByPath.Add(IndexTreesForCompilation(entry.Compilation));
        }

        return new VerdictCompilations(rootFullPath, compilations, projectContexts, treesByPath, []);
    }

    // Build the per-compilation `path -> SyntaxTree` index from the
    // compilation's own `SyntaxTrees` enumeration. Shared between
    // `BuildAsync`'s command-line path (the trees it just parsed) and
    // `FromCompilations`' workspace-already-built path (the trees the
    // caller's compilations already hold). The lookups (`KeyAt`,
    // `ProjectsOf`, `ScanSuppressions`) consume this index unchanged.
    // A `Compilation.SyntaxTrees` enumeration gives exactly the trees
    // that compilation sees; Roslyn does not share `SyntaxTree` instances
    // across compilations, so an `Include` shared between two projects
    // yields two distinct trees that share a `FilePath`. The index key
    // is the tree's `FilePath`, so the two-tree case lands under one
    // key per compilation (the last write wins), and the fail-closed
    // `CheckAcrossProjects` (`CheckAll`) will surface a hash mismatch
    // between the two as `Changed`.
    private static Dictionary<string, SyntaxTree> IndexTreesForCompilation(Compilation compilation)
    {
        Dictionary<string, SyntaxTree> index = [with(PathStringComparer)];
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            string path = (tree.FilePath ?? string.Empty).Replace('\\', '/');
            if (path.Length > 0)
            {
                index[path] = tree;
            }
        }

        return index;
    }

    // One invocation: parse the arguments, read the sources, build the
    // references, build the compilation, index the trees by normalised
    // path. A parse exception becomes a `VerdictProblem` (the lint maps it
    // to SY-EVIDENCE) and the result is null; every other outcome is an
    // empty-but-valid compilation.
    private static async Task<ProjectCompilation?> TryBuildOneAsync(
        CscInvocation invocation, List<VerdictProblem> problems, Dictionary<string, SourceText> sourceCache, ReferenceMode referenceMode, CancellationToken ct)
    {
        CSharpCommandLineArguments parsed;
        try
        {
            parsed = CSharpCommandLineParser.Default.Parse(
                invocation.Arguments,
                baseDirectory: invocation.ProjectDirectory,
                sdkDirectory: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            problems.Add(new VerdictProblem(
                invocation.ProjectName,
                invocation.TargetFramework,
                $"Csc command line failed to parse ({ex.GetType().Name}: {ex.Message}); verdicts cannot be checked"));
            return null;
        }

        List<SyntaxTree> trees = await ParseSourcesAsync(parsed, sourceCache, ct).ConfigureAwait(false);
        List<MetadataReference> references = referenceMode is ReferenceMode.Load ? BuildReferences(parsed) : [];

        Compilation compilation = CSharpCompilation.Create(
            parsed.CompilationName ?? invocation.ProjectName,
            trees,
            references,
            parsed.CompilationOptions);

        // The version comes from the parsed command line, not from the
        // compilation: a compilation with no tree (every listed source
        // file missing) reports Roslyn's default version, which would
        // name a version the build never used.
        string languageVersion = parsed.ParseOptions.LanguageVersion.MapSpecifiedToEffectiveVersion().ToDisplayString();
        return new ProjectCompilation(invocation.ProjectName, compilation, IndexTreesForCompilation(compilation), languageVersion);
    }

    // The path comparison the tree dictionary and any future path equality
    // check use: case-insensitive on Windows (the OS reports the same file
    // under both `C:\Repo` and `c:\repo`), case-sensitive everywhere else.
    // Defined once for this file per case 0006 step 7 T2 review.
    private static StringComparer PathStringComparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // Reads each source file into a `SourceText` exactly once per
    // `BuildAsync` call (TOCTOU guard, case 0006 step 7 T3 part 1 close):
    // the cache lives for the duration of one call only, keyed by the
    // normalised absolute path (PathStringComparer), and the same
    // `SourceText` is handed to every compilation that includes the file
    // (a target framework sibling, a `<Compile Include="...">` from a
    // different project) so the compilation, `KeyAt`, `BodyHash`, and
    // the suppression scan all read from one in-memory buffer. A cache
    // hit skips the disk read entirely; a cache miss reads with
    // `parsed.Encoding ?? UTF8` (the encoding the build itself used) so
    // a non-ASCII source file the build accepted parses the same way
    // here.
    private static async Task<List<SyntaxTree>> ParseSourcesAsync(
        CSharpCommandLineArguments parsed, Dictionary<string, SourceText> sourceCache, CancellationToken cancellationToken)
    {
        Encoding encoding = parsed.Encoding ?? Encoding.UTF8;
        List<SyntaxTree> trees = [];
        foreach (CommandLineSourceFile source in parsed.SourceFiles)
        {
            string fullPath = FoldSeparatorsOnWindows(Path.GetFullPath(source.Path));
            if (!File.Exists(fullPath))
            {
                continue;
            }

            if (!sourceCache.TryGetValue(fullPath, out SourceText? text))
            {
                // Cache miss: read the file once and wrap the result in a
                // SourceText so every later compile-and-check cycle (a
                // different target framework's compilation, the verdict
                // pass, the suppression scan) sees the exact bytes the
                // build just emitted, with no second disk read between
                // the verdict lookup and the compilation that backs it.
                string rawText = await File.ReadAllTextAsync(fullPath, encoding, cancellationToken).ConfigureAwait(false);
                text = SourceText.From(rawText, encoding);
                sourceCache[fullPath] = text;
            }

            // The `SourceText` already carries its encoding (set by
            // `SourceText.From(rawText, encoding)` above), so the
            // `CSharpSyntaxTree.ParseText(SourceText, ...)` overload that
            // does not take an `Encoding` parameter is the right one. The
            // same `SourceText` instance is shared with every other
            // compilation that includes the file and with `KeyAt` /
            // `BodyHash`, so a `tree.GetText()` later returns this exact
            // buffer (no second disk read).
            SyntaxTree tree = CSharpSyntaxTree.ParseText(
                text,
                parsed.ParseOptions,
                path: fullPath,
                cancellationToken: cancellationToken);
            trees.Add(tree);
        }

        return trees;
    }

    private static List<MetadataReference> BuildReferences(CSharpCommandLineArguments parsed)
    {
        List<MetadataReference> references = [];
        foreach (CommandLineReference reference in parsed.MetadataReferences)
        {
            string raw = reference.Reference;
            if (string.IsNullOrEmpty(raw) || !File.Exists(raw))
            {
                continue;
            }

            string refPath = FoldSeparatorsOnWindows(Path.GetFullPath(raw));
            references.Add(MetadataReference.CreateFromFile(refPath, reference.Properties));
        }

        return references;
    }

    // Fold '\' into '/' on Windows only (#873): on Unix a backslash is an ordinary file-name
    // character, so folding it would make the profile verdict read a different file than the
    // build compiled.
    private static string FoldSeparatorsOnWindows(string path) =>
        OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;

    // Resolve the member a finding sits in against the per-project
    // compilations. The finding's path is repository-relative, '/'-
    // separated; the tree's path is the absolute full path recorded
    // when the syntax tree was parsed. The first compilation that has
    // a tree matching the file wins, with the project's listing in
    // the finding's `projects` breaking ties when the same file is
    // shared across multiple compilations (a `<Compile Include="...">`
    // from a sibling project). `column` is 1-based; `line` is 1-based.
    // Position = start of `line`, plus `column - 1`, clamped to the
    // line (a mis-parsed column beyond the line's end would otherwise
    // throw).
    public SymbolKey? KeyAt(string repoRelativePath, int line, int column, IReadOnlyList<string> projects)
    {
        ArgumentNullException.ThrowIfNull(repoRelativePath);
        ArgumentNullException.ThrowIfNull(projects);

        string fullPath = ResolveRepoRelative(repoRelativePath);

        List<int> candidates = [];
        for (int i = 0; i < _compilations.Count; i++)
        {
            if (_treesByPath[i].ContainsKey(fullPath))
            {
                candidates.Add(i);
            }
        }

        if (candidates.Count is 0)
        {
            return null;
        }

        candidates.Sort((a, b) => CompareCandidates(a, b, projects));

        foreach (int index in candidates)
        {
            SyntaxTree tree = _treesByPath[index][fullPath];
            SymbolKey? key = KeyAtIn(index, tree, line, column);
            if (key is not null)
            {
                return key;
            }
        }

        return null;
    }

    // The project names and target frameworks whose compilations include
    // the file at `repoRelativePath`, sorted ordinal and deduplicated
    // (case 0006 step 7 T3, R-083 attribution): the suppression scan
    // emits one SY-SUPPRESS finding per counting site, and the
    // `Finding` carries the same project/target-framework list the
    // SARIF-supplied ones do (the JSON ProfileReportBuilder produces
    // does not include them, but the in-memory `Finding` is shared
    // with the verdict pass and the message text, so a consistent
    // shape matters for the future tests). The lookup uses
    // `_treesByPath`, the per-compilation index `BuildAsync` built
    // from the cached `SourceText`s; a path outside every compilation
    // returns two empty lists.
    public (IReadOnlyList<string> Projects, IReadOnlyList<string> TargetFrameworks) ProjectsOf(string repoRelativePath)
    {
        ArgumentNullException.ThrowIfNull(repoRelativePath);
        string fullPath = ResolveRepoRelative(repoRelativePath);

        HashSet<string> projects = [with(StringComparer.Ordinal)];
        HashSet<string> targetFrameworks = [with(StringComparer.Ordinal)];
        for (int i = 0; i < _compilations.Count; i++)
        {
            if (_treesByPath[i].ContainsKey(fullPath))
            {
                _ = projects.Add(_projectNames[i]);
                _ = targetFrameworks.Add(_targetFrameworks[i]);
            }
        }

        return (
            projects.Order(StringComparer.Ordinal).ToArray(),
            targetFrameworks.Order(StringComparer.Ordinal).ToArray());
    }

    // The language-version rows the census (case 0006 R-030) serialises:
    // one row per compilation, carrying the project name and TFM the
    // invocation (or arch's `VerdictProjectCompilation`) recorded and the
    // effective C# language version the compilation was created with: for
    // `BuildAsync` the version of the parsed Csc command line (so a project
    // whose sources are all missing still names the version the build used),
    // for `FromCompilations` `CSharpCompilation.LanguageVersion` (the cast is
    // safe: those are arch's C# workspace loads). Sorted by project then target framework
    // (ordinal), so the caller can serialise the rows without re-sorting.
    public IReadOnlyList<ProjectLanguageVersion> LanguageVersions()
    {
        List<ProjectLanguageVersion> rows = [with(_compilations.Count)];
        for (int i = 0; i < _compilations.Count; i++)
        {
            rows.Add(new ProjectLanguageVersion(
                _projectNames[i],
                _targetFrameworks[i],
                _languageVersions[i]));
        }

        return [.. rows
            .OrderBy(static r => r.Project, StringComparer.Ordinal)
            .ThenBy(static r => r.TargetFramework, StringComparer.Ordinal),
            ];
    }

    // The R-083 suppression scan (case 0006 step 7 T3): every changed
    // `.cs` file the lint profile pass names in `repoRelativePaths`
    // (the `/`-normalised, repository-relative keys from
    // `WorkingTreeChange.Lines`) is scanned against the head
    // compilations, and every `#pragma warning disable <ids>`
    // directive and every `[SuppressMessage]` /
    // `[UnconditionalSuppressMessage]` attribute becomes one site
    // per ID or one site with a `null` rule ID for a non-literal
    // `checkId` (fail closed).
    //
    // The scan walks the cached `SourceText`/tree pair `BuildAsync`
    // produced: the same buffer the verdict pass reads, with no second
    // disk read between the verdict lookup and the suppression scan.
    // A path that no compilation includes (a changed file outside the
    // build graph) is silently skipped — the gate never runs against a
    // file the build did not compile, and the suppression scan would
    // not know what attributes or directives to look for.
    //
    // Every compilation that includes the file is scanned (case 0006
    // step 7 T3 point 2 review 4): each compilation parses the file
    // with its own preprocessor symbols, so an attribute inside an
    // `#if NET8_0` branch is only a node in the net8 tree, and a
    // single-tree scan would miss it (fail open). The output list is
    // de-duplicated by `(path, startLine, startColumn, ruleId)`
    // afterwards, so a directive or attribute that is active in
    // several target frameworks collapses into one site.
    public IReadOnlyList<SuppressionSite> ScanSuppressions(IReadOnlyCollection<string> repoRelativePaths)
    {
        ArgumentNullException.ThrowIfNull(repoRelativePaths);
        if (repoRelativePaths.Count is 0)
        {
            return [];
        }

        List<SuppressionSite> sites = [];
        foreach (string repoRel in repoRelativePaths)
        {
            if (string.IsNullOrEmpty(repoRel))
            {
                continue;
            }

            string fullPath = ResolveRepoRelative(repoRel);
            for (int i = 0; i < _compilations.Count; i++)
            {
                if (!_treesByPath[i].TryGetValue(fullPath, out SyntaxTree? tree))
                {
                    continue;
                }

                SuppressionScan.Collect(tree, _compilations[i], repoRel, sites);
            }
        }

        HashSet<(string Path, int StartLine, int StartColumn, string? RuleId)> seen
            = new(sites.Count, SiteKeyComparer.Instance);
        List<SuppressionSite> unique = [with(sites.Count)];
        foreach (SuppressionSite site in sites)
        {
            if (seen.Add((site.Path, site.StartLine, site.StartColumn, site.RuleId)))
            {
                unique.Add(site);
            }
        }

        return unique;
    }

    // The (Path, StartLine, StartColumn, RuleId) equality comparer
    // the dedup step uses. Null RuleId is its own bucket: a directive
    // with no IDs is filtered above, so a null here is always the
    // fail-closed attribute site; two such sites on the same line
    // collapse into one.
    private sealed class SiteKeyComparer : IEqualityComparer<(string Path, int StartLine, int StartColumn, string? RuleId)>
    {
        public static readonly SiteKeyComparer Instance = new();
        public bool Equals(
            (string Path, int StartLine, int StartColumn, string? RuleId) x,
            (string Path, int StartLine, int StartColumn, string? RuleId) y)
        {
            return x.StartLine == y.StartLine
                && x.StartColumn == y.StartColumn
                && string.Equals(x.RuleId, y.RuleId, StringComparison.Ordinal)
                && string.Equals(x.Path, y.Path, StringComparison.Ordinal);
        }

        public int GetHashCode((string Path, int StartLine, int StartColumn, string? RuleId) obj)
            => HashCode.Combine(obj.Path, obj.StartLine, obj.StartColumn, obj.RuleId);
    }

    private int CompareCandidates(int a, int b, IReadOnlyList<string> projects)
    {
        int prefA = ProjectMatchRank(a, projects);
        int prefB = ProjectMatchRank(b, projects);
        return prefA != prefB ? prefA.CompareTo(prefB) : a.CompareTo(b);
    }

    private int ProjectMatchRank(int compilationIndex, IReadOnlyList<string> projects)
    {
        string compilationName = _projectNames[compilationIndex];
        foreach (string project in projects)
        {
            if (ProjectMatches(compilationName, project))
            {
                return 0;
            }
        }

        return 1;
    }

    // The finding may carry `App.csproj` while the compilation stores the
    // bare name `App`. Strip a trailing `.csproj` (case-insensitive) and
    // compare again. A `.fsproj` or `.vbproj` finding is not a finding for
    // a C# compilation.
    private static bool ProjectMatches(string compilationProjectName, string findingProject)
    {
        if (string.Equals(compilationProjectName, findingProject, StringComparison.Ordinal))
        {
            return true;
        }

        return findingProject.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            && string.Equals(compilationProjectName, findingProject[..^7], StringComparison.Ordinal);
    }

    private SymbolKey? KeyAtIn(int compilationIndex, SyntaxTree tree, int line, int column)
    {
        SourceText text = tree.GetText(CancellationToken.None);
        return line >= 1 && text.Lines.Count >= line
            ? ResolveKeyAtLine(_compilations[compilationIndex], tree, text, line, column)
            : null;
    }

    private static SymbolKey? ResolveKeyAtLine(Compilation compilation, SyntaxTree tree, SourceText text, int line, int column)
    {
        TextLine textLine = text.Lines[line - 1];
        int startOfLine = textLine.Start;
        int endOfLine = textLine.End;
        int oneBased = Math.Max(1, column);
        int offset = startOfLine + Math.Min(oneBased - 1, Math.Max(0, endOfLine - startOfLine));
        SemanticModel model = compilation.GetSemanticModel(tree);
        return SymbolIdentity.KeyAt(model, offset);
    }

    private string ResolveRepoRelative(string repoRelativePath)
    {
        string trimmed = repoRelativePath.TrimStart('/');
        return (_repositoryRoot + "/" + trimmed).Replace('\\', '/');
    }

    // The Roslyn-free verdict check the lint calls (case 0006 step 7 T3
    // part 1): every entry in `entries` whose rule id passes `owns` is
    // checked against the per-project compilations with the
    // fail-closed semantics of `VerdictCheck.CheckAcrossProjects`
    // (case 0006 step 7 T3 part 1 close): for every project in which
    // the symbol is found in some compilation, it must be found in
    // every compilation of that project — a verdict that covers a
    // `net8` method that is `#if`-gated out of `net10` does not
    // silently survive a multi-targeted build, because `net10` is the
    // place a `#if`-drift would surface and the verdict would otherwise
    // hide it. The returned list is in file order (the order `entries`
    // provides). Lint threads its rule-id predicate
    // (`!ProfileRuleOwnership.IsArchOwned`) so an arch-owned verdict
    // entry never trips over a finding the lint classified.
    public IReadOnlyList<VerdictCheckResult> CheckAll(IReadOnlyList<VerdictEntry> entries, Func<string, bool> owns)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(owns);

        List<VerdictCheckResult> results = [];
        foreach (VerdictEntry entry in entries)
        {
            if (!owns(entry.Rule))
            {
                continue;
            }

            results.Add(VerdictCheck.CheckAcrossProjects(entry, _compilations, _projectNames));
        }

        return results;
    }

    // Project-context result: the project name (without extension), the
    // CSharpCompilation the Csc command line parsed into, and the
    // dictionary the per-compilation KeyAt lookup reads first (path ->
    // tree, PathComparison comparer: case-insensitive on Windows so
    // `C:\Repo\foo.cs` and `c:\repo\foo.cs` collide, ordinal elsewhere).
    // Three fields, not a tuple, so MA0191 does not flag the constructor
    // and a future field (target framework, output type, ...) can be
    // added without touching the call sites.
    private sealed record ProjectCompilation(string ProjectName, Compilation Compilation, Dictionary<string, SyntaxTree> TreesByPath, string LanguageVersion);
}