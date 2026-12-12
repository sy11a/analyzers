using System.Xml;
using System.Xml.Linq;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The projects whose Csc evidence an affected run consumes (#1184), and so the
// only projects the evidence round must compile again. Every other consumer of
// the build evidence reads nothing from a project outside this set:
//
//  - R-081 / R-082 (MethodRiskReport) read the compilation of a production
//    project only when one of its Csc sources is a changed file, and report a
//    missing record (SYT-RUN) for a built production project that owns a changed
//    .cs file as its deepest owner. That is the first group below.
//  - R-086 (SmallCandidatesReport, T26b) reads the compilation of every medium
//    or large test project that ran. That is the second group.
//  - The other-configuration list comes from the project contexts the logger
//    sees, not from Csc, so an incremental build records it the same way.
//
// A production project that links a source from another directory
// (Compile Include="..\x.cs") may compile a changed file it does not own, so it
// is forced whenever it is in the build: whether a linked file changed is only
// known from the Csc record that is being asked for.
internal sealed class ForcedCscSet
{
    private static readonly string[] _reportedTiers = ["medium", "large"];

    private ForcedCscSet(IReadOnlyList<string> projects) => Projects = projects;

    public IReadOnlyList<string> Projects { get; }

    public static ForcedCscSet Compute(AffectedRunInputs inputs, IReadOnlyList<TestProject> running, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        SortedSet<string> projects = [with(StringComparer.Ordinal)];
        foreach (TestProject project in running)
        {
            if (_reportedTiers.Contains(project.Tier.Tier, StringComparer.Ordinal))
            {
                _ = projects.Add(PathHelper.NormalizeAbsolute(project.ProjectPath));
            }
        }

        List<string> headProjectDirectories = [.. inputs.Changes.HeadProjectFiles
            .Select(static p => TestChangeAnalyzer.GetProjectDirectory(p)),];
        foreach (string project in inputs.ProductionProjects)
        {
            if (!inputs.BuiltProjects.Contains(project))
            {
                continue;
            }

            if (MethodRiskReport.HasChangedCsAsDeepestOwner(project, headProjectDirectories, repositoryRoot, inputs)
                || LinksSourcesFromElsewhere(project))
            {
                _ = projects.Add(project);
            }
        }

        return new ForcedCscSet([.. projects]);
    }

    // One SY-BUILDLOG problem per forced project without a Csc record: the forced
    // rebuild is the one thing that guarantees the record, so a missing one is the
    // same evidence problem as a rejected record - the run fails closed.
    public List<ToolProblem> MissingEvidence(CscEvidenceIndex index, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        List<ToolProblem> problems = [];
        foreach (string project in Projects)
        {
            if (index.TryGet(project, out _))
            {
                continue;
            }

            string relative = PathHelper.ToRepoRelative(project, repositoryRoot);
            problems.Add(new ToolProblem(
                BuildEvidenceReader.ProblemId,
                $"no Csc record was produced for {relative} although the run forced its compilation; R-081, R-082 and R-086 cannot be evaluated"));
        }

        return problems;
    }

    // A project file that cannot be read or parsed counts as linking: forcing a
    // project is the safe side, a missed link is a silent gap.
    private static bool LinksSourcesFromElsewhere(string projectPath)
    {
        XDocument document;
        try
        {
            document = XDocument.Load(projectPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return true;
        }

        foreach (XElement compile in document.Descendants().Where(static e => e.Name.LocalName is "Compile"))
        {
            string include = (string?)compile.Attribute("Include") ?? (string?)compile.Attribute("Update") ?? string.Empty;
            if (include.Contains("..", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
