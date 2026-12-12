using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// The base-text walk of the debt-edge per-file check (case 0006 R-052, S-5).
// For one changed file whose head walk produced at least one debt-only
// candidate, the file's swapped base tree is loaded through the supplied
// memoised loader (shared with the SYA0107 / SYA0101 metric judgement,
// so the base is read at most once per file: see
// `ArchProfileWalk.PerFileBaseLoader`), walked through the SAME
// RuleEngine with `reportDebtOnly: true`, and the keys of every
// debt-only decision's DebtEdges are collected. The ArchProfileWalk
// turns the keys into "what this file already used at the base ref"; a
// candidate whose edge is not in that set becomes SYA0005. A base use
// that does not bind in the substituted compilation contributes no edge,
// so the file's debt edges look empty and every new debt-edge use in
// the head falls to SYA0005.
internal static class ArchProfileDebtEdges
{
    // The key of a debt edge as the spec defines it (R-052): the rule's
    // `from` together with the target AS WRITTEN in architecture.yaml, so
    // it reads identically at the base ref and at the head. The two
    // halves come from the same DebtEdge in both walks, but the DebtEdge
    // objects are different instances; comparing by their textual key is
    // the only way the head set and the base set agree.
    internal readonly record struct DebtEdgeKey(string From, string TargetAsWritten);

    public static async Task<HashSet<DebtEdgeKey>> ComputeBaseSetAsync(
        IBaseTreeSource baseSource,
        RuleEngine engine,
        CancellationToken ct)
    {
        HashSet<DebtEdgeKey> baseSet = [];

        (SyntaxTree Tree, SemanticModel Model)? loaded = await baseSource.LoadAsync(ct).ConfigureAwait(false);
        if (loaded is null)
        {
            return baseSet;
        }

        foreach (Use use in UseWalker.Walk(loaded.Value.Tree, loaded.Value.Model, ct))
        {
            UseDecision decision = engine.Decide(use.SourceNamespace, use.Used, reportDebtOnly: true);
            if (!decision.IsDebtOnly)
            {
                continue;
            }

            foreach (DebtEdge edge in decision.DebtEdges)
            {
                _ = baseSet.Add(new DebtEdgeKey(edge.Rule.From, edge.Target.TargetAsWritten()));
            }
        }

        return baseSet;
    }
}
