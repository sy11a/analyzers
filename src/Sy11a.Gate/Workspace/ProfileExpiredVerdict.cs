namespace Sy11a.Gate.Workspace;

// One verdict the head compilations could no longer apply (case 0006
// R-081): the rule ID and the symbol's documentation comment ID it was
// recorded against, the reason the operator gave, the approval date and
// the way the verdict no longer applies. State is "gone" when the symbol
// could not be found in any compiled project, "changed" when it was
// found but the body hash no longer matches.
public sealed record ProfileExpiredVerdict(string Rule, string Symbol, string State, string Reason, string Approved);
