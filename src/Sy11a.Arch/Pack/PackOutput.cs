using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Assembles a `PackDocument` for the touched set and renders it with
// `PackRenderer`. The header line is always written and does not count
// against the budget. The query (`rules`) renders section 1 only; the
// pack renders sections 1 ("Rules"), 2 ("Debt"), 4 ("Metrics"), 5
// ("Change coupling") and 6 ("Structure") within
// `PackPolicy.BudgetTokens`. Section 3 (reuse) is built in P3. `budgetTokens: null`
// means no budget (case 0005 R-005, the queries).
//
// The package version and the jscpd pin are read directly from the
// `Sy11a.Arch.Cli` types they live in, so the pack layer only needs
// `ArchCli` and `ArchCatalog` (one-direction dependency:
// Pack -> Cli, Catalog).
//
// In profile mode (case 0006, R-050 to R-062) `profileMode: true` adds
// the ` | profile` part to the header, drops the per-symbol
// `metric_debt` items from the Debt section, and appends
// ` (report only)` to the three non-cyclomatic metric keys (R-062).
// With `profileMode: false` the output is byte-identical to today.
internal static class PackOutput
{
    internal static string BuildForRules(
        TouchedSet touched,
        ArchitectureManifest manifest,
        RuleEngine engine,
        bool profileMode)
    {
        ArgumentNullException.ThrowIfNull(touched);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(engine);

        PackDocument document = new(
            Header: PackHeader.Format(
                budgetTokens: null,
                EmbeddedPackageVersion.PackageVersion,
                JscpdPolicy.Version,
                profileMode),
            Sections:
            [
                RulesSectionBuilder.Build(touched, manifest, engine),
            ]);

        return PackRenderer.Render(document, budgetTokens: null);
    }

    internal static async Task<string> BuildForPackAsync(
        TouchedSet touched,
        ArchitectureManifest manifest,
        RuleEngine engine,
        LoadedSolution loaded,
        string repositoryRoot,
        int budgetTokens,
        bool profileMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(touched);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        // Section 5 ("Change coupling"): the guards are the ones above
        // (the touched set, the loaded solution and the repository root
        // are checked before the section is built), and a touched set
        // without a file yields the empty section - the pack renderer
        // skips a section whose `KeptCount` is 0.
        PackSection couplingSection = touched.Files.Count is 0
            ? new PackSection("Change coupling", [])
            : await CouplingSectionBuilder.BuildForTouchedFilesAsync(
                CouplingSectionBuilder.BuildTouchedFiles(touched),
                loaded,
                repositoryRoot,
                cancellationToken).ConfigureAwait(false);
        PackSection reuseSection = ReuseSectionBuilder.Build(QueryHelpers.RootTypeIds(touched), loaded, repositoryRoot, cancellationToken);

        PackDocument document = new(
            Header: PackHeader.Format(
                budgetTokens,
                EmbeddedPackageVersion.PackageVersion,
                JscpdPolicy.Version,
                profileMode),
            Sections:
            [
                RulesSectionBuilder.Build(touched, manifest, engine),
                DebtSectionBuilder.Build(touched, manifest, engine, profileMode),
                reuseSection,
                MetricsSectionBuilder.Build(touched, loaded, profileMode, repositoryRoot, cancellationToken),
                couplingSection,
                StructureSectionBuilder.Build(touched, manifest, loaded, cancellationToken),
            ]);

        return PackRenderer.Render(document, budgetTokens);
    }

    // The review pack (case 0005 P4, R-004): sections 1 (rules), 2 (debt),
    // 3 (advisory) and 4 (catalog suggestions); the base ref + base sha
    // stamp the diff header so two runs on the same tree print the same bytes.
    internal static string BuildForPackDiff(
        PackDiffInputs inputs,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        PackDocument document = new(
            Header: PackHeader.FormatDiff(
                PackPolicy.BudgetTokens,
                EmbeddedPackageVersion.PackageVersion,
                JscpdPolicy.Version,
                inputs.BaseRef,
                inputs.BaseSha,
                inputs.ProfileMode),
            Sections:
            [
                RulesSectionBuilder.Build(inputs.Touched, inputs.Manifest, inputs.Engine),
                DebtSectionBuilder.Build(inputs.Touched, inputs.Manifest, inputs.Engine, inputs.ProfileMode),
                AdvisorySectionBuilder.Build(inputs.AdvisoryClones, inputs.StructuralCandidates, inputs.UnmarkedShapes),
                CatalogSuggestionsSectionBuilder.Build(inputs, cancellationToken),
            ]);

        return PackRenderer.Render(document, PackPolicy.BudgetTokens);
    }

    // The on-demand `similar` query (case 0005 R-005): section 3 only,
    // no budget, same format as the pack. The caller hands in the root
    // type ids directly (the resolved type's doc id, or, for a member,
    // its containing type's doc id); the reuse walk does not need a
    // synthetic touched file.
    internal static string BuildForSimilar(
        IReadOnlyList<string> rootTypeIds,
        LoadedSolution loaded,
        string repositoryRoot,
        bool profileMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rootTypeIds);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        PackSection reuseSection = ReuseSectionBuilder.Build(rootTypeIds, loaded, repositoryRoot, cancellationToken);
        return QueryHelpers.RenderQuery(reuseSection, profileMode);
    }

    // The on-demand `refs` query (case 0005 R-005): one section,
    // "References", no budget, same Markdown format.
    internal static async Task<string> BuildForRefsAsync(
        ISymbol symbol,
        LoadedSolution loaded,
        string repositoryRoot,
        bool profileMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        PackSection referencesSection = await ReferencesSectionBuilder.BuildAsync(symbol, loaded, repositoryRoot, cancellationToken).ConfigureAwait(false);
        return QueryHelpers.RenderQuery(referencesSection, profileMode);
    }
}
