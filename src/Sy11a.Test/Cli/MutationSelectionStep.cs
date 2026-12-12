using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Cli;

// The survivor-selection step shared by `mutate --affected` and
// `mutate --full` (case 0002 M4, T43/T44; R-091, R-093). Builds one
// `MethodComplexityIndex` and one `NamespaceResolver` per production
// project, groups the runs into manifest-module scores, and feeds the
// merged runs to `SurvivorSelector.Select`. Platform references are
// shared across projects; an unrestored project falls back to them
// and gets a note.
internal static class MutationSelectionStep
{
    public static async Task<MutationSelectionResult?> RunAsync(
        IReadOnlyList<MutationRunResult> runs,
        IReadOnlyList<MutationRunSummary> runSummaries,
        IReadOnlyList<string> skippedLarge,
        IReadOnlyDictionary<string, string> productionDirectories,
        IReadOnlyList<TestProjectFacts> facts,
        IReadOnlyList<ManifestModule> manifestModules,
        ChangedLines? changedLines,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(runSummaries);
        ArgumentNullException.ThrowIfNull(skippedLarge);
        ArgumentNullException.ThrowIfNull(productionDirectories);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(manifestModules);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        IReadOnlyDictionary<string, TestProjectFacts> factsByPath = TestProjectKind.ByNormalizedPath(facts);

        // Shared across every production project's index — the runtime's
        // trusted platform assemblies do not depend on the project.
        IReadOnlyList<MetadataReference> platformReferences = BuildPlatformReferences();

        IndexBuildResult? result = await BuildProjectIndicesAsync(
            productionDirectories,
            factsByPath,
            platformReferences,
            repositoryRoot,
            changedLines,
            cancellationToken).ConfigureAwait(false);
        if (result is null)
        {
            return null;
        }

        SurvivorSelection selection = SelectSurvivors(runs, productionDirectories, result.Indices, changedLines);
        SurvivorCounts counts = new(
            selection.SurvivedMutants,
            selection.SurvivedLines,
            selection.DroppedByCap,
            selection.NoFastTest);

        IReadOnlyList<MutationModuleScore> moduleScores = ComputeModuleScores(runs, manifestModules, productionDirectories, result.NamespaceResolvers);
        return new MutationSelectionResult(
            selection.Survivors,
            counts,
            result.Notes,
            runSummaries,
            moduleScores,
            skippedLarge);
    }

    // Builds every production project's MethodComplexityIndex and
    // NamespaceResolver; returns null on a tool failure so the caller exits 2.
    private static async Task<IndexBuildResult?> BuildProjectIndicesAsync(
        IReadOnlyDictionary<string, string> productionDirectories,
        IReadOnlyDictionary<string, TestProjectFacts> factsByPath,
        IReadOnlyList<MetadataReference> platformReferences,
        string repositoryRoot,
        ChangedLines? changedLines,
        CancellationToken cancellationToken)
    {
        Dictionary<string, MethodComplexityIndex> indices = [with(StringComparer.Ordinal)];
        Dictionary<string, NamespaceResolver> namespaceResolvers = [with(StringComparer.Ordinal)];
        List<string> notes = [];

        // `changedLines == null`: --full (R-093) — `BuildOneIndexAsync`
        // builds a per-project whole-file `ChangedLines` from the
        // sources it reads. A non-null `changedLines`: --affected —
        // index only those changed lines.
        foreach (KeyValuePair<string, string> entry in productionDirectories)
        {
            IndexBuildOutcome outcome = await BuildOneIndexAsync(
                entry.Key,
                entry.Value,
                factsByPath,
                platformReferences,
                repositoryRoot,
                changedLines,
                cancellationToken).ConfigureAwait(false);

            if (outcome.Kind is IndexBuildOutcomeKind.ToolFailure)
            {
                return null;
            }

            indices[entry.Value] = outcome.Index!;
            namespaceResolvers[entry.Value] = outcome.NamespaceResolver!;

            if (outcome.Unrestored)
            {
                notes.Add($"{entry.Value}: not restored (no readable obj/project.assets.json), so its methods are ranked with the platform references only");
            }
        }

        return new IndexBuildResult(indices, namespaceResolvers, notes);
    }

    private static SurvivorSelection SelectSurvivors(
        IReadOnlyList<MutationRunResult> runs,
        IReadOnlyDictionary<string, string> productionDirectories,
        IReadOnlyDictionary<string, MethodComplexityIndex> indices,
        ChangedLines? changedLines)
    {
        Func<string, int, int> complexityAt = BuildComplexityAt(productionDirectories, indices);
        IReadOnlyList<MutationRunResult> scoped = FilterToChangedLines(runs, changedLines);
        return SurvivorSelector.Select(scoped, complexityAt, TestPolicy.MutationSurvivorCap);
    }

    // Keeps mutants whose start line is on a changed line; null `changedLines` keeps every mutant (R-093).
    internal static IReadOnlyList<MutationRunResult> FilterToChangedLines(
        IReadOnlyList<MutationRunResult> runs,
        ChangedLines? changedLines)
    {
        if (changedLines is null)
        {
            return runs;
        }

        List<MutationRunResult> filtered = [with(runs.Count)];
        foreach (MutationRunResult run in runs)
        {
            List<MutantResult>? kept = null;
            foreach (MutantResult mutant in run.Mutants)
            {
                if (changedLines.Touches(mutant.File, mutant.StartLine, mutant.StartLine))
                {
                    (kept ??= []).Add(mutant);
                }
            }

            filtered.Add(run with { Mutants = kept ?? (IReadOnlyList<MutantResult>)[] });
        }

        return filtered;
    }

    private static IReadOnlyList<MutationModuleScore> ComputeModuleScores(
        IReadOnlyList<MutationRunResult> runs,
        IReadOnlyList<ManifestModule> manifestModules,
        IReadOnlyDictionary<string, string> productionDirectories,
        IReadOnlyDictionary<string, NamespaceResolver> namespaceResolvers)
    {
        Func<string, int, string?> namespaceAt = BuildNamespaceAt(productionDirectories, namespaceResolvers);
        return ModuleGrouping.GroupByModule(runs, manifestModules, namespaceAt);
    }

    private sealed record IndexBuildResult(
        IReadOnlyDictionary<string, MethodComplexityIndex> Indices,
        IReadOnlyDictionary<string, NamespaceResolver> NamespaceResolvers,
        List<string> Notes);

    // 0 when no tracked directory owns the file or no index has a changed
    // method covering the line; the documented "no changed method" floor.
    private static Func<string, int, int> BuildComplexityAt(
        IReadOnlyDictionary<string, string> productionDirectories,
        IReadOnlyDictionary<string, MethodComplexityIndex> indices)
    {
        IReadOnlyList<string> projectDirectories = [.. productionDirectories.Values];
        return (file, line) =>
        {
            string? owner = TestChangeAnalyzer.DeepestContaining(projectDirectories, file);
            if (owner is null)
            {
                return 0;
            }

            return indices.TryGetValue(owner, out MethodComplexityIndex? idx) ? idx.ComplexityAt(file, line) : 0;
        };
    }

    private enum IndexBuildOutcomeKind
    {
        Success,
        ToolFailure,
    }

    private sealed class IndexBuildOutcome
    {
        private IndexBuildOutcome(
            IndexBuildOutcomeKind kind,
            MethodComplexityIndex? index,
            NamespaceResolver? namespaceResolver,
            bool unrestored)
        {
            Kind = kind;
            Index = index;
            NamespaceResolver = namespaceResolver;
            Unrestored = unrestored;
        }

        public IndexBuildOutcomeKind Kind { get; }

        public MethodComplexityIndex? Index { get; }

        public NamespaceResolver? NamespaceResolver { get; }

        public bool Unrestored { get; }

        public static IndexBuildOutcome Success(MethodComplexityIndex index, NamespaceResolver resolver, bool unrestored) =>
            new(kind: IndexBuildOutcomeKind.Success, index: index, namespaceResolver: resolver, unrestored: unrestored);

        public static IndexBuildOutcome Fail() =>
            new(kind: IndexBuildOutcomeKind.ToolFailure, index: null, namespaceResolver: null, unrestored: false);
    }

    // Reads sources, the language version, and the per-project references;
    // returns the failure outcome on an I/O problem (the caller exits 2).
    private static async Task<IndexBuildOutcome> BuildOneIndexAsync(
        string productionProjectCsproj,
        string productionProjectDirectory,
        IReadOnlyDictionary<string, TestProjectFacts> factsByPath,
        IReadOnlyList<MetadataReference> platformReferences,
        string repositoryRoot,
        ChangedLines? changedLines,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<(string AbsolutePath, string Text)> sources;
        try
        {
            sources = ProductionSources.Read(productionProjectDirectory, repositoryRoot);
        }
        catch (SourceReadException ex)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync(
                $"sy11a-test: could not read sources for {productionProjectDirectory}: {ex.Message}",
                CancellationToken.None)
                .ConfigureAwait(false);
            return IndexBuildOutcome.Fail();
        }

        // `--full` (`changedLines == null`, R-093) marks every source
        // file of this production project as whole-file so the
        // `MethodComplexityIndex` ranks every method it owns. Built
        // from the same read above, so the file set matches what the
        // index actually compiles and there is no second walk.
        // `--affected` (non-null `changedLines`) uses the real diff as-is.
        ChangedLines indexChangedLines = changedLines
            ?? BuildWholeFileChangedLines(sources, repositoryRoot);

        string langVersion = ResolveLangVersion(productionProjectCsproj, factsByPath);
        string? targetFramework = ResolveTargetFramework(productionProjectCsproj, factsByPath);
        string projectDirectoryAbsolute = PathHelper.CombineUnderRoot(repositoryRoot, productionProjectDirectory);
        string assetsPath = Path.Combine(projectDirectoryAbsolute, "obj", "project.assets.json");

        (IReadOnlyList<CompileAsset> assets, bool unrestored) =
            await TryReadPackageAssetsAsync(assetsPath, targetFramework, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<MetadataReference> references = BuildProjectReferences(assets, platformReferences);
        MethodComplexityIndex index = MethodComplexityIndex.Build(
            sources,
            references,
            langVersion,
            repositoryRoot,
            indexChangedLines,
            cancellationToken);
        NamespaceResolver namespaceResolver = NamespaceResolver.Build(sources, repositoryRoot, cancellationToken);
        return IndexBuildOutcome.Success(index, namespaceResolver, unrestored);
    }

    // Same lookup the complexity index uses, then asks the project's resolver.
    private static Func<string, int, string?> BuildNamespaceAt(
        IReadOnlyDictionary<string, string> productionDirectories,
        IReadOnlyDictionary<string, NamespaceResolver> namespaceResolvers)
    {
        IReadOnlyList<string> projectDirectories = [.. productionDirectories.Values];
        return (file, line) =>
        {
            string? owner = TestChangeAnalyzer.DeepestContaining(projectDirectories, file);
            if (owner is null)
            {
                return null;
            }

            return namespaceResolvers.TryGetValue(owner, out NamespaceResolver? resolver)
                ? resolver.NamespaceAt(file, line)
                : null;
        };
    }

    // Per-project `ChangedLines` for `--full`: every source file the
    // step just read is `WholeFile = true`. The relative path uses the
    // same forward-slash normalisation `ChangedMethodFinder` applies,
    // so the lookup matches.
    private static ChangedLines BuildWholeFileChangedLines(
        IReadOnlyList<(string AbsolutePath, string Text)> sources,
        string repositoryRoot)
    {
        Dictionary<string, ChangedFileLines> files = [with(StringComparer.Ordinal)];
        foreach ((string absolutePath, string _) in sources)
        {
            if (!PathHelper.IsUnder(absolutePath, repositoryRoot))
            {
                continue;
            }

            string relative = PathHelper.ToRepoRelative(absolutePath, repositoryRoot);
            files[relative] = new ChangedFileLines(WholeFile: true, Ranges: []);
        }

        return new ChangedLines(files, repositoryRoot);
    }

    // Empty assets (missing file, I/O error, or an empty parse for the
    // TFM) means "unrestored" — the index falls back to platform references.
    private static async Task<(IReadOnlyList<CompileAsset> Assets, bool Unrestored)> TryReadPackageAssetsAsync(
        string assetsPath,
        string? targetFramework,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(assetsPath))
        {
            return ([], Unrestored: true);
        }

        string assetsText;
        try
        {
            assetsText = await File.ReadAllTextAsync(assetsPath, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return ([], Unrestored: true);
        }
        catch (UnauthorizedAccessException)
        {
            return ([], Unrestored: true);
        }

        IReadOnlyList<CompileAsset> assets = ProjectAssets.Compile(assetsText, targetFramework);
        if (assets.Count is 0)
        {
            return (assets, Unrestored: true);
        }

        return (assets, Unrestored: false);
    }

    // The TFM is null when the facts file does not list one: ProjectAssets
    // then picks the first `targets` key in file order.
    private static string? ResolveTargetFramework(
        string productionProjectCsproj,
        IReadOnlyDictionary<string, TestProjectFacts> factsByPath)
    {
        if (!factsByPath.TryGetValue(PathHelper.NormalizeAbsolute(productionProjectCsproj), out TestProjectFacts? fact))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(fact.TargetFramework))
        {
            return fact.TargetFramework;
        }

        foreach (string candidate in fact.TargetFrameworks.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = candidate.Trim();
            if (trimmed.Length is not 0)
            {
                return trimmed;
            }
        }

        return null;
    }

    // The MSBuild-evaluated language version, or empty when the project has
    // no facts entry; MethodComplexityIndex falls back to LanguageVersion.Latest.
    private static string ResolveLangVersion(
        string productionProjectCsproj,
        IReadOnlyDictionary<string, TestProjectFacts> factsByPath)
    {
        if (!factsByPath.TryGetValue(PathHelper.NormalizeAbsolute(productionProjectCsproj), out TestProjectFacts? fact))
        {
            return string.Empty;
        }

        return fact.LangVersion;
    }

    // The trusted baseline every compilation sees. Built once per
    // `mutate` run; the per-project package references are added on top.
    private static IReadOnlyList<MetadataReference> BuildPlatformReferences()
    {
        List<MetadataReference> references = [];
        string? trusted = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (!string.IsNullOrEmpty(trusted))
        {
            foreach (string path in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (File.Exists(path))
                {
                    references.Add(MetadataReference.CreateFromFile(path));
                }
            }
        }

        return references;
    }

    // Takes the first folder the asset exists in; skips an asset that
    // exists nowhere on the search path.
    private static IReadOnlyList<MetadataReference> BuildProjectReferences(
        IReadOnlyList<CompileAsset> assets,
        IReadOnlyList<MetadataReference> platformReferences)
    {
        List<MetadataReference> references = [.. platformReferences];
        foreach (CompileAsset asset in assets)
        {
            string? absolute = FindExistingAbsolute(asset);
            if (absolute is not null)
            {
                references.Add(MetadataReference.CreateFromFile(absolute));
            }
        }

        return references;
    }

    private static string? FindExistingAbsolute(CompileAsset asset)
    {
        foreach (string folder in asset.PackageFolders)
        {
            string candidate = folder + asset.RelativePath;
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
