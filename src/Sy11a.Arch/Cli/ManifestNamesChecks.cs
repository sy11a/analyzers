using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Manifest name checks (case 0004 R-025, plan Shape 7):
//   - SYA1101: a layer or module pattern that matches no namespace of the solution
//   - SYA1102: a rule that allows no use anywhere, or a target of a rule that
//     allowed no use anywhere
//   - SYA1103: a `debt` target hit by no use in any project
//
// All three are run over the whole solution (no `--affected` narrowing).
internal static class ManifestNamesChecks
{
    public static void Run(RulePassContext context, List<Finding> findings)
    {
        CheckUnmatchedPatterns(context, findings);
        CheckDeadRules(context, findings);
        CheckDeadTargets(context, findings);
        CheckDeadDebtTargets(context, findings);
    }

    // SYA1101: a layer or module pattern that matches no source namespace of any
    // non-test project in the solution.
    private static void CheckUnmatchedPatterns(RulePassContext context, List<Finding> findings)
    {
        HashSet<string> sourceNamespaces = new(context.SourceNamespaces, StringComparer.Ordinal);
        ArchitectureManifest manifest = context.Manifest;
        string manifestPath = RepoRelativeManifest(context);

        foreach (ManifestLayer layer in manifest.Layers)
        {
            CheckLayerPatterns(layer, sourceNamespaces, manifestPath, findings);
        }

        foreach (ManifestModule module in manifest.Modules)
        {
            CheckModulePatterns(module, sourceNamespaces, manifestPath, findings);
        }
    }

    private static void CheckLayerPatterns(ManifestLayer layer, HashSet<string> sourceNamespaces, string manifestPath, List<Finding> findings)
    {
        foreach (NamespacePattern pattern in layer.Namespaces)
        {
            if (PatternMatchesAny(pattern, sourceNamespaces))
            {
                continue;
            }

            findings.Add(NewFinding(
                "SYA1101",
                manifestPath,
                pattern.Span,
                $"pattern '{pattern.Pattern}' of layer '{layer.Name}' matches no namespace in the solution"));
        }
    }

    private static void CheckModulePatterns(ManifestModule module, HashSet<string> sourceNamespaces, string manifestPath, List<Finding> findings)
    {
        foreach (NamespacePattern pattern in module.Patterns)
        {
            if (PatternMatchesAny(pattern, sourceNamespaces))
            {
                continue;
            }

            findings.Add(NewFinding(
                "SYA1101",
                manifestPath,
                pattern.Span,
                $"pattern '{pattern.Pattern}' of module '{module.Name}' matches no namespace in the solution"));
        }
    }

    private static bool PatternMatchesAny(NamespacePattern pattern, HashSet<string> sourceNamespaces)
    {
        foreach (string ns in sourceNamespaces)
        {
            if (pattern.Matches(ns))
            {
                return true;
            }
        }

        return false;
    }

    // SYA1102 for a non-debt rule hit by no use anywhere: one finding at the
    // rule, as before. Debt rules keep SYA1103 per target and get no SYA1102.
    private static void CheckDeadRules(RulePassContext context, List<Finding> findings)
    {
        HashSet<ManifestRule> hitRules = [.. context.Engine.HitRules];
        ForEachRule(context, debt: false, (rule, manifestPath) =>
        {
            if (hitRules.Contains(rule))
            {
                return;
            }

            findings.Add(NewFinding(
                "SYA1102",
                manifestPath,
                rule.Span,
                $"rule from '{rule.From}' allows no use anywhere in the solution; remove it or fix it"));
        });
    }

    // SYA1102 for a non-debt rule that is hit: one finding per target that
    // allowed no use anywhere. Located at the target's span.
    private static void CheckDeadTargets(RulePassContext context, List<Finding> findings)
    {
        HashSet<ManifestRule> hitRules = [.. context.Engine.HitRules];
        HashSet<RuleTarget> hitTargets = [.. context.Engine.HitTargets];
        ForEachRule(context, debt: false, (rule, manifestPath) =>
        {
            if (!hitRules.Contains(rule))
            {
                return;
            }

            ReportUnhitTargets(rule, hitTargets, "SYA1102", manifestPath, findings, target =>
                $"target '{TargetDisplay(target)}' of the rule from '{rule.From}' allows no use anywhere in the solution; remove it");
        });
    }

    // SYA1103: a `debt: true` rule whose target was hit by no use anywhere.
    private static void CheckDeadDebtTargets(RulePassContext context, List<Finding> findings)
    {
        HashSet<RuleTarget> hit = [.. context.Engine.HitDebtTargets];
        ForEachRule(context, debt: true, (rule, manifestPath) =>
            ReportUnhitTargets(rule, hit, "SYA1103", manifestPath, findings, target =>
                $"debt edge '{rule.From}' -> '{TargetDisplay(target)}' occurs in no project; remove it from architecture.yaml"));
    }

    // The shared scaffold of the three dead-name checks: every rule with the
    // given `debt` flag, with the repo-relative manifest path for findings.
    private static void ForEachRule(RulePassContext context, bool debt, Action<ManifestRule, string> action)
    {
        string manifestPath = RepoRelativeManifest(context);
        foreach (ManifestRule rule in context.Manifest.Rules)
        {
            if (rule.Debt != debt)
            {
                continue;
            }

            action(rule, manifestPath);
        }
    }

    // The shared per-target loop of the two target checks (SYA1102 targets,
    // SYA1103 debt targets): one finding per target the engine never hit.
    private static void ReportUnhitTargets(
        ManifestRule rule,
        HashSet<RuleTarget> hit,
        string ruleId,
        string manifestPath,
        List<Finding> findings,
        Func<RuleTarget, string> message)
    {
        foreach (RuleTarget target in rule.To)
        {
            if (hit.Contains(target))
            {
                continue;
            }

            findings.Add(NewFinding(ruleId, manifestPath, target.Span, message(target)));
        }
    }

    private static string RepoRelativeManifest(RulePassContext context) =>
        PathHelper.ToRepoRelative(context.ManifestPath, context.RepositoryRoot);

    private static string TargetDisplay(RuleTarget target)
    {
        return target.Kind switch
        {
            RuleTargetKind.NamespacePattern => "N:" + target.Value,
            RuleTargetKind.PackagedSet => "@" + target.Value,
            _ => target.Value,
        };
    }

    private static Finding NewFinding(string ruleId, string path, LinePositionSpan span, string message)
    {
        // The orchestrating session owns the catalog wording, so the finding
        // only carries the rule id and the message — path and span point at
        // the manifest so the user can jump straight to the offending line.
        return new Finding(
            RuleId: ruleId,
            Level: "error",
            Message: message,
            Path: path,
            StartLine: span.Start.Line + 1,
            StartColumn: span.Start.Character + 1,
            EndLine: span.End.Line + 1,
            EndColumn: span.End.Character + 1,
            Projects: [],
            TargetFrameworks: []);
    }
}