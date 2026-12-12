namespace Sy11a.Docs.Rules;

// The limits of the session start sets: the budget of the set of each
// harness, and whether the drift between the two sets blocks.
internal sealed record SessionSetLimits(int ClaudeBudget, int OpencodeBudget, bool BlockDrift);
