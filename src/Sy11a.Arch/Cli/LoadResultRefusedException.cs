namespace Sy11a.Arch.Cli;

// A load result the parent refuses (#1369 S2b). Thrown by the validator's
// checks and caught in one place, LoadResultReader (and SolutionRebuilder
// for its own refusals), which turns it into the LoadOutcome.Failed of the
// run: exit 2, never retried, never answered by a host load. RuleId is
// SY-SANDBOX when the child did not deliver a valid answer, SY-LOAD where
// plan section 1.3 names the refusal for what the result says about the
// repository (a control character in a name, a path outside the allowed
// roots, a non-C# project, a project the solution lists and the result
// lacks).
internal sealed class LoadResultRefusedException : Exception
{
    public LoadResultRefusedException(string reason, string ruleId)
        : base(reason) => RuleId = ruleId;

    public string RuleId { get; }

    public static LoadResultRefusedException Sandbox(string reason) => new(reason, LoadOutcome.SandboxRuleId);

    public static LoadResultRefusedException Load(string reason) => new(reason, LoadOutcome.LoadRuleId);

    public LoadOutcome.Failed ToFailed() => new($"the workspace load result was refused: {Message} (#1369)", RuleId);
}
