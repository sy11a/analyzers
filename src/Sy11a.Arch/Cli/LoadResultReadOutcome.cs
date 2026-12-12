namespace Sy11a.Arch.Cli;

// The answer of LoadResultReader (#1369 S2b): a validated result to
// rebuild, or the failure of the run - the child's own valid Failed answer
// (its rule id, its reason neutralised) or the parent's refusal of the
// result (SY-SANDBOX or SY-LOAD).
internal abstract record LoadResultReadOutcome
{
    internal sealed record Accepted(ValidatedLoadResult Result) : LoadResultReadOutcome;

    internal sealed record Refused(LoadOutcome.Failed Failure) : LoadResultReadOutcome;
}
