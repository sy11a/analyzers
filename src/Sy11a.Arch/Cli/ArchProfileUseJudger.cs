using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// One file's uses walked through `UseWalker.Walk`, judged by
// `RuleEngine.Decide`, and recorded as ProfileFindings. Lifted out of
// `ArchProfileWalk.Walk` so the per-file loop stays small. A debt-only
// allow (`UseDecision.IsDebtOnly`) is collected as a candidate for SYA0005;
// the walker then asks for the file's debt-edge base set (R-052, S-5) and
// emits one SYA0005 finding per candidate none of whose debt edges is in
// the base set. The structural findings (SYA0001, SYA0002) are unchanged.
internal static class ArchProfileUseJudger
{
    // One head-tree use that `RuleEngine.Decide(..., reportDebtOnly: true)`
    // classified as debt-only (allowed only because a `debt: true` target
    // listed it). `Edges` keeps the order `RuleEngine` built the list in:
    // the message picks the first one. `Path` is the change's repository-
    // relative key, the same form the ProfileFinding uses.
    internal sealed record DebtOnlyCandidate(Use Use, ImmutableArray<DebtEdge> Edges, string Path);

    public static void WalkAndJudge(
        SyntaxTree tree,
        SemanticModel model,
        RuleEngine engine,
        string normalisedPath,
        List<ProfileFinding> findings,
        List<DebtOnlyCandidate> candidates,
        CancellationToken ct)
    {
        foreach (Use use in UseWalker.Walk(tree, model, ct))
        {
            UseDecision decision = engine.Decide(use.SourceNamespace, use.Used, reportDebtOnly: true);
            ProfileFinding? finding = decision.Kind switch
            {
                UseDecisionKind.NotAllowed => BuildFinding("SYA0001", normalisedPath, use, UseMessages.NotAllowed(use, decision)),
                UseDecisionKind.Denied => BuildFinding("SYA0002", normalisedPath, use, UseMessages.Denied(use, decision)),
                _ => null,
            };
            if (finding is not null)
            {
                findings.Add(finding);
            }

            if (decision.IsDebtOnly)
            {
                candidates.Add(new DebtOnlyCandidate(use, decision.DebtEdges, normalisedPath));
            }
        }
    }

    private static ProfileFinding BuildFinding(string ruleId, string path, Use use, string message)
    {
        LinePosition start = use.Location.GetLineSpan().StartLinePosition;
        LinePosition end = use.Location.GetLineSpan().EndLinePosition;
        return new ProfileFinding(
            RuleId: ruleId,
            Level: "error",
            Message: message,
            Path: path,
            StartLine: start.Line + 1,
            StartColumn: start.Character + 1,
            EndLine: end.Line + 1,
            EndColumn: end.Character + 1);
    }
}