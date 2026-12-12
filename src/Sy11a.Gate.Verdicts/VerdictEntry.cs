namespace Sy11a.Gate.Verdicts;

// One operator verdict (case 0006 R-080): the rule ID the verdict covers, the
// symbol's documentation comment ID, the SHA-256 prefix of the member's body,
// the reason the operator recorded, and the approval date.
public sealed record VerdictEntry(string Rule, string Symbol, string BodyHash, string Reason, DateOnly Approved);