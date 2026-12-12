using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Applies the Sy11aAnalyzersVersion policy (case 0001 R-060) and writes the
// failure report when it does not pass.
internal static class CheckPolicyRunner
{
    public static int? Run(LoadOutcome.Ok ok, IProjectEvaluation referenceReader, bool affected, string outputFullPath, string repositoryRoot)
    {
        ToolProblem? policyProblem = Evaluate(ok.Solution, referenceReader);
        return Report(policyProblem, affected, outputFullPath, repositoryRoot);
    }

    // Runs after solution evaluation (so it reuses the loaded projects and
    // the same recorded evaluation `CheckProjectGraphBuilder` just read; the
    // load child evaluated each project once, so SYA1001 / SYA1002's reference
    // walk and this property read share one MSBuild evaluation per project)
    // and before any rule pass, so a version mismatch short-circuits the run
    // with exit 2 instead of paying for six rule passes that will all be discarded.
    // Empty values are skipped: a project without the property does not apply
    // the policy at all (sy11a-lint's SY-NOPOLICY). The pure entry point in
    // `PolicyVersionCheck.Evaluate` decides whether the run continues.
    // ArchLoader (pack, rules, similar, refs) asks the same question.
    internal static ToolProblem? Evaluate(LoadedSolution loaded, IProjectEvaluation referenceReader)
    {
        string expected = EmbeddedPackageVersion.PackageVersion;
        List<(string ProjectName, string Version)> observed = [];
        foreach (LoadedProject loadedProject in loaded.Projects)
        {
            if (string.IsNullOrEmpty(loadedProject.FilePath))
            {
                continue;
            }

            string version = referenceReader.GetProperty(loadedProject.FilePath, RecordedEvaluation.AnalyzersVersionProperty);
            observed.Add((loadedProject.Name, version));
        }

        return PolicyVersionCheck.Evaluate(expected, observed);
    }

    private static int? Report(ToolProblem? policyProblem, bool affected, string outputFullPath, string repositoryRoot)
    {
        if (policyProblem is null)
        {
            return null;
        }

        string policyMode = affected ? "affected" : "full";
        CheckReport policyReport = CheckReportBuilder.Build(CheckStatus.Error, Array.Empty<Finding>(), policyMode) with { Problems = [policyProblem] };
        return CheckReportWriter.Writer.WriteAndReport(policyReport, outputFullPath, repositoryRoot);
    }
}