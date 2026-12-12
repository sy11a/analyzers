using Microsoft.CodeAnalysis;

namespace Sy11a.Gate.Variants;

// The census over one set of `Compilation`s (case 0006 R-030, K2b):
// every variant family the registry covers, plus the count of distinct
// C# files the counts walked over (K2). One dedup'd tree list feeds both
// numbers, so the count of files and the count of sites always agree.
//
// Takes `IEnumerable<Compilation>` and returns the local
// `VariantCensusResult` / `VariantFamilyCount` types, so this layer does
// not depend on the gate's workspace types (`CensusVariant`,
// `CensusVariantCount`, `CensusReport`) or on `VerdictCompilations`.
// The lint's `ProfileCensus` passes `compilations.All` in and shapes the
// result into the gate's `CensusReport`; arch (track D) parses base-ref
// files with the same signature on its own.
//
// `IEnumerable<Compilation>` (not `IReadOnlyList`) matches how the two
// callers hand compilations over - `VerdictCompilations.All` is a
// `IReadOnlyList<Compilation>`, which is an `IEnumerable<Compilation>`,
// and arch's own list is the same - without forcing this layer to know
// about either caller.
public static class VariantCensus
{
    /// <summary>
    /// Counts every variant of every variant family of the registry over
    /// the supplied <paramref name="compilations"/>, plus the count of
    /// distinct C# files the counts walked over. The trees are
    /// deduplicated by repository-relative path so a file that compiles
    /// in two target frameworks (a multi-targeted project) is counted
    /// once, never twice. See <see cref="VariantCensusResult"/> for the
    /// shape of the result and <see cref="VariantFamilyCount"/> for the
    /// shape of each family's row.
    /// </summary>
    public static VariantCensusResult Count(IEnumerable<Compilation> compilations, string repository, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(compilations);
        ArgumentNullException.ThrowIfNull(repository);

        IReadOnlyList<SyntaxTree> trees = RepositoryTrees(compilations, repository, ct);
        int csharpFiles = trees.Count;

        List<VariantFamilyCount> families = [with(VariantCounters.All.Count)];
        foreach (VariantCounter counter in VariantCounters.All)
        {
            SortedDictionary<string, int> sums = [with(StringComparer.Ordinal)];
            foreach (string variant in counter.Variants)
            {
                sums[variant] = 0;
            }

            foreach (SyntaxTree tree in trees)
            {
                IReadOnlyDictionary<string, int> counts = counter.Count(tree, ct);
                foreach (KeyValuePair<string, int> entry in counts)
                {
                    sums[entry.Key] += entry.Value;
                }
            }

            families.Add(new VariantFamilyCount(
                counter.Family,
                counter.RuleIds,
                [.. sums.Select(static kvp => new KeyValuePair<string, int>(kvp.Key, kvp.Value))]));
        }

        return new VariantCensusResult(csharpFiles, families);
    }

    // The repository's C# source trees, deduplicated by repository-relative
    // path (ordinal, '/' separators). Every tree from `compilations` whose
    // normalised FilePath is under `repository` (full-path, ordinal prefix
    // check with a trailing '/' separator) and whose path segments hold no
    // `obj` or `bin` name is kept; a file that compiles in two target
    // frameworks (a multi-targeted project) lands as one tree (the first
    // one `compilations` yields), and the duplicate is dropped so its
    // sites are not counted twice. A `CancellationToken` is honoured once
    // per compilation (before walking its trees) so a long census can be
    // cancelled without reading every tree of every compilation.
    private static IReadOnlyList<SyntaxTree> RepositoryTrees(IEnumerable<Compilation> compilations, string repository, CancellationToken ct)
    {
        string repositoryPrefix = NormalizePrefix(repository);
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        List<SyntaxTree> trees = [];
        foreach (Compilation compilation in compilations)
        {
            ct.ThrowIfCancellationRequested();
            foreach (SyntaxTree tree in compilation.SyntaxTrees)
            {
                string filePath = (tree.FilePath ?? string.Empty).Replace('\\', '/');
                if (!filePath.StartsWith(repositoryPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                string relative = filePath[repositoryPrefix.Length..];
                if (HasObjectSegment(relative))
                {
                    continue;
                }

                if (!seen.Add(relative))
                {
                    continue;
                }

                trees.Add(tree);
            }
        }

        return trees;
    }

    private static string NormalizePrefix(string repository)
    {
        string normalised = repository.Replace('\\', '/');
        if (!normalised.EndsWith('/', StringComparison.Ordinal))
        {
            normalised += "/";
        }

        return normalised;
    }

    private static bool HasObjectSegment(string relativePath)
    {
        foreach (string segment in relativePath.Split('/'))
        {
            if (string.Equals(segment, "obj", StringComparison.Ordinal)
                || string.Equals(segment, "bin", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}