using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Test;

// Pure core of the R-081 / R-082 rules (T25b). Computes CRAP and the
// small-tier branch coverage of every changed method, and returns the
// findings. The all-tiers coverage is the union of every test project's
// report (FileCoverage.Merge); the small-tier coverage is the union of the
// small projects' reports. Both are pure inputs, no file system, no I/O.
// R-081, R-082 / R-083: SYT-CRAP is an error on every changed method;
// SYT-COMPLEX is an error when a small test project references the production
// project (input.SmallTested) and a note otherwise (R-082, R-087).
//
// `coverageComplete` says that the coverage of this run is the coverage of
// the full run (every tier ran and the build recorded its compiler inputs).
// When it does not hold — a partial tier filter, or no build at all
// (#1079) — the rules are not checked: the verdict of a partial measurement
// is not the verdict of the full run, so the evaluator judges nothing and
// the report names the rules as not checked instead.
internal static class MethodRiskEvaluator
{
    public static List<Finding> Evaluate(
        IReadOnlyList<MethodRiskInput> methods,
        FileCoverage allTiers,
        FileCoverage smallTier,
        bool coverageComplete = true)
    {
        ArgumentNullException.ThrowIfNull(methods);
        ArgumentNullException.ThrowIfNull(allTiers);
        ArgumentNullException.ThrowIfNull(smallTier);

        List<(Finding Result, string Name)> findings = [];
        foreach (MethodRiskInput input in methods)
        {
            EvaluateCrap(input, allTiers, coverageComplete, findings);
            EvaluateComplex(input, allTiers, smallTier, coverageComplete, findings);
        }

        findings.Sort(static (a, b) =>
        {
            int path = string.CompareOrdinal(a.Result.Path, b.Result.Path);
            if (path is not 0)
            {
                return path;
            }

            int line = a.Result.StartLine.CompareTo(b.Result.StartLine);
            if (line is not 0)
            {
                return line;
            }

            int rule = string.CompareOrdinal(a.Result.RuleId, b.Result.RuleId);
            if (rule is not 0)
            {
                return rule;
            }

            return string.CompareOrdinal(a.Name, b.Name);
        });

        List<Finding> sorted = [with(findings.Count)];
        foreach ((Finding result, _) in findings)
        {
            sorted.Add(result);
        }

        return sorted;
    }

    // CRAP (R-081): own cyclomatic complexity squared times the cube of the
    // uncovered share, plus the cyclomatic complexity. A method is above the
    // threshold when its displayed CRAP (rounded away from zero) exceeds
    // TestPolicy.CrapThreshold. A method with no coverage entry (R-080 has
    // already reported the unmeasured file) is left alone, the same way the
    // changed-lines rule skips it. A run whose coverage is not the coverage
    // of the full run judges nothing: the rule is not checked there, and the
    // report says so (`MethodRiskReport.NotChecked`).
    private static void EvaluateCrap(
        MethodRiskInput input,
        FileCoverage allTiers,
        bool coverageComplete,
        List<(Finding Result, string Name)> findings)
    {
        ChangedMethod method = input.Method;
        if (!coverageComplete)
        {
            return;
        }

        if (!allTiers.Files.TryGetValue(method.Path, out IReadOnlyDictionary<int, int>? lines))
        {
            return;
        }

        int total = 0;
        int covered = 0;
        for (int line = method.BodyStartLine; line <= method.BodyEndLine; line++)
        {
            if (lines.TryGetValue(line, out int hits))
            {
                total++;
                if (hits > 0)
                {
                    covered++;
                }
            }
        }

        if (total is 0)
        {
            return;
        }

        double cov = (double)covered / total;
        int cc = method.CyclomaticComplexity;
        double crap = (Math.Pow(cc, 2) * Math.Pow(1.0 - cov, 3)) + cc;
        double displayed = Math.Round(crap, 1, MidpointRounding.AwayFromZero);
        if (displayed <= TestPolicy.CrapThreshold)
        {
            return;
        }

        double pct = cov * 100.0;
        string message = string.Create(CultureInfo.InvariantCulture,
            $"CRAP of {method.Name} is {displayed:0.0}, above the threshold of {TestPolicy.CrapThreshold} (cyclomatic complexity {cc}, line coverage {pct:0.0}% from all tiers)");
        findings.Add((new Finding(
            "SYT-CRAP",
            "error",
            message,
            method.Path,
            method.Line,
            1,
            method.Line,
            1,
            [],
            []), method.Name));
    }

    // Complex method without small tests (R-082): the changed method's own
    // cyclomatic complexity is at least the threshold, and small tests cover
    // less than the floor of its branches. The total comes from all-tiers
    // (the small set is a subset); the covered count comes from the small
    // set, each line capped at its all-tiers total (a small project cannot
    // cover more branches than the compiler emitted). A method with no
    // all-tiers branches (zero `condition-coverage` lines in the body) is
    // skipped: a complex method with no branches is reported by SYT-CRAP
    // alone. A run whose coverage is not the coverage of the full run
    // judges nothing: the rule is not checked there, and the report says so
    // (`MethodRiskReport.NotChecked`).
    private static void EvaluateComplex(
        MethodRiskInput input,
        FileCoverage allTiers,
        FileCoverage smallTier,
        bool coverageComplete,
        List<(Finding Result, string Name)> findings)
    {
        ChangedMethod method = input.Method;
        if (!coverageComplete)
        {
            return;
        }

        int cc = method.CyclomaticComplexity;
        if (cc < TestPolicy.ComplexMethodThreshold)
        {
            return;
        }

        if (!allTiers.Branches.TryGetValue(method.Path, out IReadOnlyDictionary<int, BranchCount>? allBranches))
        {
            return;
        }

        _ = smallTier.Branches.TryGetValue(method.Path, out IReadOnlyDictionary<int, BranchCount>? smallBranches);

        (int total, int covered) = SumBranchCoverage(method, allBranches, smallBranches);
        if (total is 0)
        {
            return;
        }

        double pct = covered * 100.0 / total;
        double displayed = Math.Round(pct, 1, MidpointRounding.AwayFromZero);
        if (displayed >= TestPolicy.SmallBranchCoverageFloor)
        {
            return;
        }

        string suffix = input.SmallTested
            ? string.Empty
            : $"; report only: no small test project references {input.ProjectName}";
        string message = string.Create(CultureInfo.InvariantCulture,
            $"{method.Name} has cyclomatic complexity {cc} (at least {TestPolicy.ComplexMethodThreshold}) and small tests cover {displayed:0.0}% of its branches ({covered}/{total}), below {TestPolicy.SmallBranchCoverageFloor}%{suffix}");
        string level = input.SmallTested ? "error" : "note";
        findings.Add((new Finding(
            "SYT-COMPLEX",
            level,
            message,
            method.Path,
            method.Line,
            1,
            method.Line,
            1,
            [],
            []), method.Name));
    }

    // The total is the sum of all-tiers branch totals on the method's body
    // lines (a line without `condition-coverage` is not a branch). The
    // covered count comes from the small tier, each line capped at its
    // all-tiers total — a small project cannot cover more branches than the
    // compiler emitted for a line.
    private static (int Total, int Covered) SumBranchCoverage(
        ChangedMethod method,
        IReadOnlyDictionary<int, BranchCount> allBranches,
        IReadOnlyDictionary<int, BranchCount>? smallBranches)
    {
        int total = 0;
        int covered = 0;
        for (int line = method.BodyStartLine; line <= method.BodyEndLine; line++)
        {
            if (!allBranches.TryGetValue(line, out BranchCount? allLine))
            {
                continue;
            }

            total += allLine.Total;
            if (smallBranches is not null && smallBranches.TryGetValue(line, out BranchCount? smallLine))
            {
                covered += Math.Min(smallLine.Covered, allLine.Total);
            }
        }

        return (total, covered);
    }
}
