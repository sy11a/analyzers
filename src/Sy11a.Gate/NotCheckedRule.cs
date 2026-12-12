namespace Sy11a.Gate;

// A rule that could not be checked, with the reason why.
public sealed record NotCheckedRule(string RuleId, string Reason);
