namespace Sy11a.Gate.Workspace;

// Per-rule census counts (R-030): how many findings the rule produced in
// the run and how many distinct files those findings sit in. No message
// text, no paths — the census file holds counts and rule IDs only.
public sealed record CensusRule(string RuleId, int Findings, int Files);
