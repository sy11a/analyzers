using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// Wires the R-081 (CRAP) and R-082 (complex method without small tests)
// rules into the affected-mode run (T25b-4). Reads the per-project
// compilations from the Csc evidence, finds the methods whose body lines
// the change touched, deduplicates them, and forwards the lot to
// MethodRiskEvaluator.Evaluate. The coverage is read by tier (all-tiers and
// small-tier), then the pure evaluator emits the findings. Every production
// project whose changed `.cs` files were not compiled because the Csc
// task was missing from its record (e.g. MSBUILDLOGTASKINPUTS was not
// honoured) adds one SYT-RUN tool problem: the gate is fail-closed, not
// silently clean.
//
// A run that cannot judge the two rules does not fail on them (#1079).
// Under `--no-build` no build ran, so the compiler inputs are not on disk
// and the rules have no method to judge; under a `--tiers` filter that
// left a selected project out the coverage was measured on a part of the
// selection, so a verdict would not be the verdict of the full run. In
// both cases the rules are 'not checked' (`MethodRiskReport.NotChecked`):
// no finding, no tool problem, and the report names the rules and the
// reason. The full affected run before the merge stays the gate.
internal static class MethodRiskReport
{
    // The rule ids of the two rules (R-081 / R-082).
    public const string CrapRuleId = "SYT-CRAP";
    public const string ComplexRuleId = "SYT-COMPLEX";

    // The reason of a run without build evidence: no build ran, so the
    // compiler inputs are not on disk and the rules have no method to judge.
    // The full affected run — the gate before the merge — checks them.
    public const string NoBuildReason = "no build evidence under --no-build; the full affected run checks them";

    // The 'not checked' decision of the two rules (#1079): the one place
    // that says which of them a run did not check, and why. The report
    // carries the entries (its `## Not checked` section), so a reader sees
    // the gap instead of a silent pass.
    //
    // Two cases, one reason each:
    //   - `--no-build`: no build ran, so the compiler inputs are not on disk
    //     and the rules have no method to judge. The full affected run
    //     checks them.
    //   - a `--tiers` filter that left a selected project out: fewer
    //     projects ran than were selected — the SAME fact the coverage
    //     downgrade decides on (`TierRunPlan.FilterExcludesProjects`),
    //     so the two rules and SYT-COVERAGE cannot disagree about whether
    //     the run was partial. A filter that excluded nothing (e.g.
    //     `--tiers small,medium` with no large project selected) measured
    //     the whole selection: the two rules are checked. Otherwise the
    //     full-tier run checks them.
    //
    // The no-build reason wins when both hold: there was no measurement at
    // all, so the tiers the run would have measured are not the point. The
    // list is empty when the run checked both rules (the normal path: a
    // build, every tier).
    public static IReadOnlyList<NotCheckedRule> NotChecked(
        bool noBuild,
        TestTierFilter? tiers,
        bool tierFilterExcludesProjects)
    {
        if (noBuild)
        {
            return
            [
                new NotCheckedRule(CrapRuleId, NoBuildReason),
                new NotCheckedRule(ComplexRuleId, NoBuildReason),
            ];
        }

        if (tiers is null || !tierFilterExcludesProjects)
        {
            return [];
        }

        string reason = $"measured on {tiers.Names} only; the full-tier run checks them";
        return
        [
            new NotCheckedRule(CrapRuleId, reason),
            new NotCheckedRule(ComplexRuleId, reason),
        ];
    }

    public static void Evaluate(
        AffectedRunInputs inputs,
        IReadOnlyList<ProjectRun> runs,
        CscEvidenceIndex evidence,
        string repositoryRoot,
        List<Finding> findings,
        List<ToolProblem> problems,
        CancellationToken ct,
        bool noBuild = false,
        TestTierFilter? tiers = null,
        bool tierFilterExcludesProjects = false)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(problems);

        // The one place that decides whether this run checks the two rules
        // (#1079): a run with no build evidence, or with a coverage measured
        // on a part of the selection (the tier filter left selected projects
        // out), does not check them.
        bool rulesChecked = NotChecked(noBuild, tiers, tierFilterExcludesProjects).Count is 0;

        using ProjectCompilations compilations = new(evidence, repositoryRoot, problems);
        List<MethodRiskInput> methods = CollectChangedMethods(inputs, evidence, compilations, repositoryRoot, ct);
        if (rulesChecked)
        {
            ReportMissingEvidence(inputs, evidence, repositoryRoot, problems);
        }

        if (methods.Count is 0)
        {
            return;
        }

        (FileCoverage allTiers, FileCoverage small) = CoverageReportReader.ReadByTier(runs, repositoryRoot);
        findings.AddRange(MethodRiskEvaluator.Evaluate(methods, allTiers, small, rulesChecked));
    }

    // Walks the production projects in ordinal order. A project contributes
    // only when the Csc index has it (no entry: ReportMissingEvidence adds the
    // SYT-RUN). Of the projects that did record a Csc task, only those with
    // at least one changed source file are evaluated. Each project's
    // compilation is asked for the methods the change touched; a null
    // compilation (loader failure or missing entry) is skipped — the loader
    // already added its SYT-RUN problem. The resulting ChangedMethod list is
    // deduplicated by (Path, BodyStartLine, Name) with the highest
    // CyclomaticComplexity kept. The owning project is the first one in
    // ordinal order; SmallTested is true when **any** owning project is
    // small-tested (a linked file or a multi-target-framework project can
    // give the same method more than one owner).
    private static List<MethodRiskInput> CollectChangedMethods(
        AffectedRunInputs inputs,
        CscEvidenceIndex evidence,
        ProjectCompilations compilations,
        string repositoryRoot,
        CancellationToken ct)
    {
        Dictionary<(string Path, int BodyStartLine, string Name), ChangedMethod> unique = [];
        Dictionary<(string Path, int BodyStartLine, string Name), string> owningProject = [];
        Dictionary<(string Path, int BodyStartLine, string Name), bool> smallTested = [];

        foreach (string project in inputs.ProductionProjects.Order(StringComparer.Ordinal))
        {
            if (!evidence.TryGet(project, out CscEvidence? entry))
            {
                continue;
            }

            CscCompilationInputs projectInputs = CscCompilationInputs.From(entry);
            if (!HasChangedSource(projectInputs.SourcePaths, inputs.Changes.ChangedLines.Files, repositoryRoot))
            {
                continue;
            }

            CSharpCompilation? compilation = compilations.Get(project, ct);
            if (compilation is null)
            {
                continue;
            }

            bool projectSmallTested = inputs.SmallTestedProjects.Contains(project);
            foreach (ChangedMethod method in ChangedMethodFinder.Find(compilation, repositoryRoot, inputs.Changes.ChangedLines, ct))
            {
                (string Path, int BodyStartLine, string Name) key = (method.Path, method.BodyStartLine, method.Name);
                if (unique.TryGetValue(key, out ChangedMethod? existing))
                {
                    if (method.CyclomaticComplexity > existing.CyclomaticComplexity)
                    {
                        unique[key] = method;
                    }

                    if (projectSmallTested)
                    {
                        smallTested[key] = true;
                    }
                }
                else
                {
                    unique[key] = method;
                    owningProject[key] = project;
                    smallTested[key] = projectSmallTested;
                }
            }
        }

        List<MethodRiskInput> result = [];
        foreach (KeyValuePair<(string Path, int BodyStartLine, string Name), ChangedMethod> entry in unique)
        {
            string project = owningProject[entry.Key];
            result.Add(new MethodRiskInput(
                entry.Value,
                smallTested[entry.Key],
                Path.GetFileNameWithoutExtension(project)));
        }

        return result;
    }

    // The recorded Sources are absolute paths resolved against the project
    // directory (CscCompilationInputs.From), so a repo-relative comparison
    // goes through PathHelper.ToRepoRelative. A source whose repo-relative
    // path is in the changed-lines map counts; otherwise the project has
    // no changed source and is skipped.
    private static bool HasChangedSource(
        IReadOnlyList<string> sourcePaths,
        IReadOnlyDictionary<string, ChangedFileLines> changedFiles,
        string repositoryRoot)
    {
        foreach (string sourcePath in sourcePaths)
        {
            string relative = PathHelper.ToRepoRelative(sourcePath, repositoryRoot);
            if (changedFiles.ContainsKey(relative))
            {
                return true;
            }
        }

        return false;
    }

    // Reports one SYT-RUN per production project that was built in this run,
    // has at least one changed `.cs` file as its deepest owning project,
    // but whose Csc evidence was not recorded (e.g. MSBUILDLOGTASKINPUTS was
    // not honoured, so the build logger skipped the Csc task for it). The
    // gate is fail-closed: a missing Csc entry would otherwise look like a
    // clean run, hiding the gap. "Was built in this run" is
    // `inputs.BuiltProjects` (every project in the solution graph for
    // AffectedKind.Full, the transitive DirectReferences closure of the
    // per-project build targets for Projects) — produced in
    // `BuildAffectedRunInputs` where the graph is in scope. The
    // deepest-owner check is `TestChangeAnalyzer.DeepestContaining` over the
    // head project directories (the same rule the coverage rule uses), so a
    // changed `.cs` file under a nested child project does not falsely match
    // its parent, and a root-level project (empty directory) is matched only
    // by a `.cs` file at the repository root.
    // A run that does not check the rules at all (no build evidence, a
    // tier filter that left a selected project out) does not report the
    // gap as a problem either: the report says the rules were not checked,
    // and why (see `MethodRiskReport.NotChecked`).
    private static void ReportMissingEvidence(
        AffectedRunInputs inputs,
        CscEvidenceIndex evidence,
        string repositoryRoot,
        List<ToolProblem> problems)
    {
        if (inputs.BuiltProjects.Count is 0)
        {
            return;
        }

        List<string> headProjectDirectories = [.. inputs.Changes.HeadProjectFiles
            .Select(static p => TestChangeAnalyzer.GetProjectDirectory(p)),];
        foreach (string project in inputs.ProductionProjects.Order(StringComparer.Ordinal))
        {
            if (evidence.TryGet(project, out _))
            {
                continue;
            }

            if (!inputs.BuiltProjects.Contains(project))
            {
                continue;
            }

            if (!HasChangedCsAsDeepestOwner(project, headProjectDirectories, repositoryRoot, inputs))
            {
                continue;
            }

            string relative = PathHelper.ToRepoRelative(project, repositoryRoot);
            problems.Add(new ToolProblem("SYT-RUN", $"no compiler inputs were recorded for {relative}; R-081 and R-082 were not evaluated"));
        }
    }

    // True when at least one changed `.cs` file has P as its deepest owning
    // project among the head working tree's `*.csproj` directories. A
    // `.cs` file is a non-`.cs` extension is skipped, so a `.cshtml` or
    // `.json` change does not count. The deepest rule uses
    // `TestChangeAnalyzer.DeepestContaining` (the same rule the coverage
    // rule uses) so a child project's change does not match its parent and
    // a root-level project's change matches only a file at the repository
    // root.
    internal static bool HasChangedCsAsDeepestOwner(
        string project,
        IReadOnlyList<string> headProjectDirectories,
        string repositoryRoot,
        AffectedRunInputs inputs)
    {
        string projectDirectory = TestChangeAnalyzer.GetProjectDirectory(
            PathHelper.ToRepoRelative(project, repositoryRoot));
        foreach (string changedFile in inputs.Changes.ChangedLines.Files.Keys)
        {
            if (!changedFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? owner = TestChangeAnalyzer.DeepestContaining(headProjectDirectories, changedFile);
            if (owner is null)
            {
                continue;
            }

            if (string.Equals(owner, projectDirectory, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
