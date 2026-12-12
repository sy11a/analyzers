namespace Sy11a.Gate.Verdicts;

// One verdict's outcome plus the entry it started from. Tools attach this
// to the expired-verdicts section of the profile report (case 0006
// step 7 R-081).
public sealed record VerdictCheckResult(VerdictEntry Entry, VerdictState State);