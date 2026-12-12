namespace Sy11a.Arch.Cli;

// Loads the solution and writes the load-failure SARIF on the failed branch.
// The orchestrator sees either a loaded `LoadOutcome.Ok`
// or a written tool-failure report and decides whether to continue.
internal static class CheckSolutionLoader
{
    public static async Task<LoadOutcome.Ok?> LoadAsync(string targetFullPath, string workingDirectory, string outputFullPath, string repositoryRoot, CancellationToken cancellationToken)
    {
        LoadOutcome outcome = await SolutionLoader.LoadAsync(targetFullPath, workingDirectory, repositoryRoot, globalProperties: null, workspace: null, cancellationToken).ConfigureAwait(false);
        if (outcome is LoadOutcome.Failed failure)
        {
            _ = CheckReportWriter.Writer.WriteAndReport(CheckReportBuilder.ToolFailureReport(failure.Reason, mode: "full", failure.RuleId), outputFullPath, repositoryRoot);
            return null;
        }

        return (LoadOutcome.Ok)outcome;
    }
}