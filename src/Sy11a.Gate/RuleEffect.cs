namespace Sy11a.Gate;

// What happens when the rule fires (0006 R-043): `block` fails the
// check, `warn` surfaces the finding without failing it.
public enum RuleEffect
{
    Block,
    Warn,
}
