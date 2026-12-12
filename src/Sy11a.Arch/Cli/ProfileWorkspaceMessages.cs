namespace Sy11a.Arch.Cli;

// One place for the "init/diagram --workspace cannot be combined with a
// target; the target comes from gate.json" stderr line. Both commands'
// SetAction lambdas print this same message; the line is shared so `init`
// and `diagram` print the same text for the same mistake.
internal static class ProfileWorkspaceMessages
{
    public const string WorkspaceAndTargetAreMutuallyExclusive =
        "sy11a-arch: --workspace cannot be combined with a target; the target comes from gate.json";
}