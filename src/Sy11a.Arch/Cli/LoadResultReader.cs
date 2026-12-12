using System.Text.Json;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The parent's read of the load child's result (#1369 S2b, plan section
// 1.3). The result is hostile input: repository code ran in the child's
// process (targets in its BuildHost, generators in the child itself) and can
// write any bytes to the file. Nothing in it may make the parent run code,
// read outside the allowed roots, inject into the report, or judge less than
// it was told to load without saying so.
//
// In order: the exit code (0 or 2, else SY-SANDBOX), the file
// (LoadResultFile: link-safe, regular, bounded, not empty), the strict JSON
// contract (LoadResultJsonContext: unknown members, duplicates, depth), the
// exact schema and nonce, the status against the exit code (Ok with 0,
// Failed with 2; any other pairing is an inconsistent answer), then for a
// Failed result its reason and rule id, and for an Ok result every check of
// LoadResultValidator. Every refusal fails the run with exit 2; none is
// retried and none falls back to a host load.
internal static class LoadResultReader
{
    private const int OkExit = 0;

    private const int FailedExit = 2;

    public static LoadResultReadOutcome Read(LoadResultReadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return PhaseTiming.Time(LoadPhases.ResultRead, () => ReadCore(request));
    }

    private static LoadResultReadOutcome ReadCore(LoadResultReadRequest request)
    {
        try
        {
            LoadResult result = Parse(request);
            return result.Status is LoadResultStatus.Failed
                ? new LoadResultReadOutcome.Refused(ChildFailure(result))
                : new LoadResultReadOutcome.Accepted(LoadResultValidator.Validate(result, request.Roots, request.ExpectedProjectFiles));
        }
        catch (LoadResultRefusedException ex)
        {
            return new LoadResultReadOutcome.Refused(ex.ToFailed());
        }
    }

    private static LoadResult Parse(LoadResultReadRequest request)
    {
        if (request.ExitCode is not (OkExit or FailedExit))
        {
            throw LoadResultRefusedException.Sandbox($"the load child exited with {LoadResultText.Count(request.ExitCode)}, not 0 or 2");
        }

        byte[] bytes = LoadResultFile.Read(request.ResultPath, request.RunDirectory);
        LoadResult result;
        try
        {
            result = JsonSerializer.Deserialize(bytes, LoadResultJsonContext.Default.LoadResult)
                ?? throw LoadResultRefusedException.Sandbox("the result file holds JSON null");
        }
        catch (JsonException ex)
        {
            throw LoadResultRefusedException.Sandbox($"the result file is not a schema v1 load result: {ShownText.Neutralise(ex.Message)}");
        }

        if (result.Schema != LoadResult.CurrentSchema)
        {
            throw LoadResultRefusedException.Sandbox($"the result has schema {LoadResultText.Count(result.Schema)}, not {LoadResultText.Count(LoadResult.CurrentSchema)}");
        }

        if (!string.Equals(result.Nonce, request.Nonce, StringComparison.Ordinal))
        {
            throw LoadResultRefusedException.Sandbox("the result's nonce is not the one the request carried");
        }

        bool consistent = result.Status switch
        {
            LoadResultStatus.Ok => request.ExitCode is OkExit && result.Failure is null,
            LoadResultStatus.Failed => request.ExitCode is FailedExit && result.Failure is not null,
            _ => false,
        };
        return consistent
            ? result
            : throw LoadResultRefusedException.Sandbox($"the result's status {ShownText.Neutralise(result.Status.ToString())} does not go with the exit code {LoadResultText.Count(request.ExitCode)} and its failure entry");
    }

    // A valid Failed answer: the child's rule id, which must be one of the
    // two a load may fail with, and its reason, bounded and neutralised.
    private static LoadOutcome.Failed ChildFailure(LoadResult result)
    {
        LoadResultFailure failure = result.Failure ?? throw LoadResultRefusedException.Sandbox("the Failed result has no failure entry");
        string ruleId = failure.RuleId is LoadOutcome.LoadRuleId or LoadOutcome.SandboxRuleId
            ? failure.RuleId
            : throw LoadResultRefusedException.Sandbox($"the result's failure names the rule id {LoadResultText.Shown(failure.RuleId, "a rule id")}, not SY-LOAD or SY-SANDBOX");
        return new LoadOutcome.Failed(LoadResultText.Shown(failure.Reason, "the failure reason"), ruleId);
    }
}
