using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// Profile mode's added `ProjectReference` pass (case 0006 R-054): a reference
// whose location sits on a changed line of a project file or of
// `Directory.Build.props` / `Directory.Build.targets` is judged as SYA1001 or
// SYA1002 with `ProjectReferenceChecks.Run`'s logic; references whose location
// is not a changed line are never judged. Skipped when no changed file is a
// project file or `Directory.Build.*` (its own checks only). The
// `RulePassContext` is built once per run by the walk through `TryBuildContext`
// (the SYA1003 pass rides on the same context) and handed in ready-made; a
// `ProjectEvaluationException` there becomes a `SY-LOAD` problem (exit 2), the
// same way `RulePasses` handles it.
internal static class ArchProfileProjectReferences
{
    // Besides any *.csproj, the files that can hold an added ProjectReference (matched case-insensitively).
    private static readonly string[] _projectFileNames =
    [
        "Directory.Build.props",
        "Directory.Build.targets",
    ];

    // Runs with the context the walk built once per run. Still a no-op for
    // its own checks when the change touches no project file
    // (`TouchesAProjectFile`), so a pure-C# change pays nothing here.
    public static (List<ProfileFinding> Findings, List<ProfileProblem> Problems) Run(
        WorkingTreeChange change,
        RulePassContext context)
    {
        List<ProfileFinding> findings = [];
        List<ProfileProblem> problems = [];

        if (!TouchesAProjectFile(change))
        {
            return (findings, problems);
        }

        RunChecks(context, change, findings, problems);

        return (findings, problems);
    }

    // Builds the project graph and the rule pass context with the same
    // reader instance: the reader caches every project it evaluates, so
    // the graph build and `ProjectReferenceChecks` below share one
    // MSBuild evaluation per project. Internal: the walk calls this once
    // per run and feeds the context to this pass and to SYA1003
    // (`NamespaceCycleChecks`). A `ProjectEvaluationException`
    // becomes a `SY-LOAD` problem in `problems` and the method returns
    // false; the caller reports the problems once and skips both passes.
    internal static bool TryBuildContext(
        LoadCommandResult.Ready ready,
        IProjectEvaluation referenceReader,
        string repositoryRoot,
        List<ProfileProblem> problems,
        CancellationToken ct,
        out RulePassContext? context)
    {
        context = null;
        ProjectGraph graph;
        try
        {
            graph = ArchLoader.BuildProjectGraph(ready.Loaded, referenceReader);
        }
        catch (ProjectEvaluationException evalFailure)
        {
            problems.Add(new ProfileProblem("SY-LOAD", evalFailure.Message));
            return false;
        }

        List<ToolProblem> contextProblems = [];
        bool built = RulePasses.BuildContext(
            ready.Loaded,
            graph,
            referenceReader,
            ready.Manifest,
            ready.ManifestPath,
            repositoryRoot,
            contextProblems,
            ct,
            out context);
        if (built)
        {
            return true;
        }

        foreach (ToolProblem problem in contextProblems)
        {
            problems.Add(new ProfileProblem(problem.Id, problem.Message));
        }

        return false;
    }

    // Runs `ProjectReferenceChecks.Run` with the change-line filter as `judgeAt`. A reference is judged
    // only when its XML location sits on a changed line of the change. A `ProjectEvaluationException`
    // (a project file MSBuild could not parse) becomes a `SY-LOAD` problem in `problems`.
    private static void RunChecks(
        RulePassContext context,
        WorkingTreeChange change,
        List<ProfileFinding> findings,
        List<ProfileProblem> problems)
    {
        List<Finding> syaFindings = [];
        try
        {
            ProjectReferenceChecks.Run(
                context,
                allowedProjectPaths: null,
                syaFindings,
                judgeAt: (path, line) => change.Lines.Touches(path, line, line));
        }
        catch (ProjectEvaluationException evalFailure)
        {
            problems.Add(new ProfileProblem("SY-LOAD", evalFailure.Message));
            return;
        }

        foreach (Finding finding in syaFindings)
        {
            findings.Add(ToProfileFinding(finding));
        }
    }

    // One Finding -> one ProfileFinding. The `Finding` carries the same
    // rule id, level, message, path, line and column the report builder
    // expects from a profile finding. Internal: the walk reuses it for
    // the SYA1003 cycle findings it adds to the symbol-wide failing list.
    internal static ProfileFinding ToProfileFinding(Finding finding)
    {
        return new ProfileFinding(
            RuleId: finding.RuleId,
            Level: finding.Level,
            Message: finding.Message,
            Path: finding.Path,
            StartLine: finding.StartLine,
            StartColumn: finding.StartColumn,
            EndLine: finding.EndLine,
            EndColumn: finding.EndColumn);
    }

    // True when the change touches a project file or `Directory.Build.*` file; new files count. The
    // `Files` keys are repository-relative and '/'-separated on every OS.
    private static bool TouchesAProjectFile(WorkingTreeChange change)
    {
        foreach (string normalisedPath in change.Lines.Files.Keys)
        {
            string fileName = Path.GetFileName(normalisedPath);
            if (fileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (string known in _projectFileNames)
            {
                if (string.Equals(fileName, known, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
