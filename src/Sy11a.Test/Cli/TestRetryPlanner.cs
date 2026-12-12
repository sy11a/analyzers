namespace Sy11a.Test.Cli;

// Plans the single flaky retry (R-075): a medium or large first run that was not
// hard-killed and exited 2 is retried once, filtered to the distinct method keys
// of its failed TRX results, in first-seen order. Small tests never retry. The
// method is pure: the retry's own process is still planned by
// TestProcessRunner.Plan from the returned request.
internal static class TestRetryPlanner
{
    internal static TestRunRequest? CreateRetry(TestRunRequest firstRun, TestRunResult firstResult, IReadOnlyList<TrxTestResult>? firstTrx)
    {
        if (firstRun.Tier.Tier is not ("medium" or "large")
            || firstResult.HardKilled
            || firstResult.ExitCode is not 2)
        {
            return null;
        }

        List<string> filterMethods = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (TrxTestResult result in firstTrx ?? [])
        {
            if (!result.Outcome.Equals("Failed", StringComparison.OrdinalIgnoreCase)
                || result.MethodKey is null
                || !seen.Add(result.MethodKey))
            {
                continue;
            }

            filterMethods.Add(result.MethodKey);
        }

        if (filterMethods.Count is 0)
        {
            return null;
        }

        return firstRun with
        {
            ResultsDirectory = Path.Combine(firstRun.ResultsDirectory, "retry"),
            TrxFileName = firstRun.ProjectName + ".retry.trx",
            FilterMethods = filterMethods,
        };
    }
}
