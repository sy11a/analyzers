using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// SYA1001 / SYA1002 look at the direct P -> Q edges of the solution (R-020, R-021).
// `CheckProjectGraphBuilder` reads the direct `<ProjectReference>` items through MSBuild evaluation,
// not through `Project.ProjectReferences` (the MSBuildWorkspace API includes
// transitively-referenced projects because MSBuild computes the closure as part of
// compilation, which would yield phantom findings for projects reachable only
// through a chain), and not through a regex on the csproj text (references declared
// in `Directory.Build.props`/`.targets` or other imports would be missed,
// `Condition`s would be ignored, and `$(...)` properties in `Include` would not be
// evaluated). MSBuild evaluation folds the imports in, honours conditions, and
// evaluates properties; the SDK's transitive references are added by targets, so
// they are not in the evaluated items, which is what we want.
//
// `referenceReader` owns one `ProjectCollection` and caches each project's
// `Reference` list by normalized path, so this loop and the later `LocateReference`
// calls share one evaluation per project.
internal static class CheckProjectGraphBuilder
{
    public static ProjectGraph? TryBuild(LoadOutcome.Ok ok, IProjectEvaluation referenceReader, string outputFullPath, string repositoryRoot)
    {
        try
        {
            return ArchLoader.BuildProjectGraph(ok.Solution, referenceReader);
        }
        catch (ProjectEvaluationException evalFailure)
        {
            _ = CheckReportWriter.Writer.WriteAndReport(
                CheckReportBuilder.ToolFailureReport(evalFailure.Message, mode: "full"),
                outputFullPath,
                repositoryRoot);
            return null;
        }
    }
}
