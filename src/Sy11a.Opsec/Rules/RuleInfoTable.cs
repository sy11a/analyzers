using Sy11a.Opsec.Inputs;

namespace Sy11a.Opsec.Rules;

// The rules of the gate (case 0013): the table the scanner iterates. SYO0001 reads the
// protected list the run loaded; SYO0002 and SYO0003 read the shipped shape file through
// the strict loader (OpsecRules) - a file the loader refuses reaches the run as SYO-RULES
// (CheckCommand), never a table with a rule silently missing. The table is built per run.
internal static class RuleInfoTable
{
    public static IReadOnlyList<IOpsecRule> For(IReadOnlyList<ProtectedFragment> fragments)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        OpsecRules shapes = OpsecRules.Embedded;
        return
        [
            new ProtectedIdentifierRule(fragments),
            new SecretShapeRule(shapes.Of(OpsecRules.SecretRuleId)),
            new EngagementDataRule(shapes.Of(OpsecRules.EngagementRuleId)),
        ];
    }
}
