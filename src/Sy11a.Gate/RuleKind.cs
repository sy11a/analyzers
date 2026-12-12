namespace Sy11a.Gate;

// The two roles a policy rule can play (0006 R-043). A `consistency`
// rule keeps every repository warning-clean in the same places, so it
// can only ever warn; a `quality` rule flags a real defect.
public enum RuleKind
{
    Consistency,
    Quality,
}
