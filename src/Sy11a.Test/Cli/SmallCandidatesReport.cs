using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Wires the R-086 small-candidates report into the Cli pipeline. One
// `ProjectCompilations` instance backs every project, with a *local* problem
// list that is then discarded: R-086 is report only, so a project that
// cannot be loaded must never change the exit code. A null compilation
// (no Csc evidence in the index, or a load failure inside the index)
// goes to `notAnalysed`; the rendering surfaces it on its own line and
// the section is dropped entirely when no medium or large project ran.
internal static class SmallCandidatesReport
{
    public static string Build(
        IReadOnlyList<ProjectRun> projectRuns,
        CscEvidenceIndex evidence,
        string repositoryRoot,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(projectRuns);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        List<ProjectRun> eligible = [.. projectRuns
            .Where(r => r.Tier is "medium" or "large")
            .DistinctBy(r => r.RepoRelativePath, StringComparer.Ordinal)
            .OrderBy(r => r.RepoRelativePath, StringComparer.Ordinal),];

        if (eligible.Count is 0)
        {
            return string.Empty;
        }

        // R-086 is report only: a project that cannot be loaded must never
        // change the exit code, so the ProjectCompilations problems list is
        // local and discarded. The "not analysed" line carries the
        // repo-relative path of every project whose compilation came back
        // null (no Csc evidence or a load failure).
        List<ToolProblem> discarded = [];
        using ProjectCompilations compilations = new(evidence, repositoryRoot, discarded);
        List<SmallCandidateProject> projects = [];
        List<string> notAnalysed = [];
        SmallTierBannedList banned = SmallTierBannedListResource.Load();
        foreach (ProjectRun run in eligible)
        {
            string absolute = Path.Combine(repositoryRoot, run.RepoRelativePath);
            CSharpCompilation? compilation = compilations.Get(absolute, ct);
            if (compilation is null)
            {
                notAnalysed.Add(run.RepoRelativePath);
                continue;
            }

            SmallCandidateScan scan = SmallCandidateFinder.Scan(compilation, banned, repositoryRoot, ct);
            projects.Add(new SmallCandidateProject(run.RepoRelativePath, run.Tier, scan));
        }

        return SmallCandidatesSection.Render(projects, notAnalysed);
    }
}
