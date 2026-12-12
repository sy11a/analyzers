using Microsoft.CodeAnalysis;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts the occurrences of each variant of one variant family in a syntax tree
/// (case 0006, per-file habit).
/// </summary>
public abstract class VariantCounter
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VariantCounter"/> class
    /// with the identity of the variant family it counts.
    /// </summary>
    /// <param name="family">
    /// The kebab-case id of the variant family (e.g. <c>var-vs-explicit</c>).
    /// </param>
    /// <param name="ruleIds">The rule ids the family stands for; may be empty.</param>
    /// <param name="variants">The kebab-case ids of the variants of the family.</param>
    protected VariantCounter(
        string family,
        IReadOnlyList<string> ruleIds,
        IReadOnlyList<string> variants)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(ruleIds);
        ArgumentNullException.ThrowIfNull(variants);

        Family = family;
        RuleIds = ruleIds;
        Variants = variants;
    }

    /// <summary>
    /// Gets the kebab-case id of the variant family this counter stands for
    /// (e.g. <c>var-vs-explicit</c>).
    /// </summary>
    public string Family { get; }

    /// <summary>
    /// Gets the rule ids this counter stands for; may be empty.
    /// </summary>
    public IReadOnlyList<string> RuleIds { get; }

    /// <summary>
    /// Gets the kebab-case ids of the variants of the family.
    /// </summary>
    public IReadOnlyList<string> Variants { get; }

    /// <summary>
    /// Returns the sites of the family in <paramref name="tree"/>, in source order.
    /// Syntax only: no semantic model, so a site that cannot be told apart by
    /// syntax is skipped.
    /// </summary>
    public IEnumerable<VariantSite> Sites(SyntaxTree tree, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);

        return SitesIterator(tree.GetRoot(cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Returns the sites of the family that <paramref name="node"/> holds
    /// (usually none or one), in source order. Syntax only: no semantic model,
    /// so a site that cannot be told apart by syntax is skipped.
    /// </summary>
    protected abstract IEnumerable<VariantSite> SitesOf(SyntaxNode node);

    /// <summary>
    /// Counts the sites of every variant of the family in <paramref name="tree"/>.
    /// Every variant id of <see cref="Variants"/> is present, at 0 when absent.
    /// </summary>
    public IReadOnlyDictionary<string, int> Count(SyntaxTree tree, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);

        SortedDictionary<string, int> counts = [with(StringComparer.Ordinal)];
        foreach (string variant in Variants)
        {
            counts[variant] = 0;
        }

        foreach (VariantSite site in Sites(tree, cancellationToken))
        {
            counts[site.Variant]++;
        }

        return counts;
    }

    private IEnumerable<VariantSite> SitesIterator(SyntaxNode root, CancellationToken cancellationToken)
    {
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (VariantSite site in SitesOf(node))
            {
                yield return site;
            }
        }
    }
}
