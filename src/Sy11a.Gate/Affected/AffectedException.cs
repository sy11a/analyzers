namespace Sy11a.Gate.Affected;

public sealed class AffectedException : Exception
{
    // The rule id a failed graph read reports under. #1369: the lint's graph
    // read runs in the build sandbox, and a sandbox that cannot be provided
    // fails the read under the sandbox's own id (SY-SANDBOX), never retried:
    // the plan is deterministic, so a second read would meet the same refusal.
    public const string GraphRuleId = "SY-GRAPH";

    // The rule id of a sandbox refusal (a graph read's sandbox, a temp root
    // the diff must not be made under, #1388).
    public const string SandboxRuleId = "SY-SANDBOX";

    public AffectedException()
    {
    }

    public AffectedException(string message) : base(message)
    {
    }

    public AffectedException(string message, Exception innerException) : base(message, innerException)
    {
    }

    public AffectedException(string message, string ruleId) : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);
        RuleId = ruleId;
    }

    // A failure under its own rule id that keeps the exception it came from
    // (the temp root's sandbox refusal, #1388).
    public AffectedException(string message, string ruleId, Exception innerException) : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);
        RuleId = ruleId;
    }

    // The constructor for a sandbox failure: `sandboxLine` is the run's
    // `sandbox:` report line (decision 0009 - "unavailable" when the sandbox
    // could not be decided, the decided line otherwise), which the report of
    // the failure carries exactly as the restore stage's refusal does.
    public AffectedException(string message, string ruleId, string sandboxLine) : this(message, ruleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxLine);
        SandboxLine = sandboxLine;
    }

    public string RuleId { get; } = GraphRuleId;

    // The `sandbox:` line of the failure's report; null for a failure that
    // is not the sandbox's (no line, as before).
    public string? SandboxLine { get; }

    public bool IsGraphFailure => string.Equals(RuleId, GraphRuleId, StringComparison.Ordinal);

    // The problem id a caller that reports a failed git read under its own
    // id (`fallback`, SY-GIT for most) reports this failure under: the
    // sandbox's id when the sandbox refused the read (#1388), the caller's
    // otherwise.
    public string ProblemIdOr(string fallback) =>
        string.Equals(RuleId, SandboxRuleId, StringComparison.Ordinal) ? SandboxRuleId : fallback;
}
