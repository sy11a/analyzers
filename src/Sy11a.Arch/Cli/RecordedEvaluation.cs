using System.Collections.Frozen;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The fixed names the load child records from each project's evaluation
// (#1369 S2b, plan section 1.1 step 5), in one table shared by the child's
// recorder, the result's validator and every caller: the child records
// exactly these, the validator refuses any other, and the parent asking for
// a name outside the table is a programming error (InvalidOperationException),
// never an empty answer.
internal static class RecordedEvaluation
{
    // SY-POLICYVERSION (ArchLoader, CheckPolicyRunner).
    public const string AnalyzersVersionProperty = "Sy11aAnalyzersVersion";

    // SYA1004: the test-support library marker and the declared read patterns.
    public const string TestSupportProperty = "Sy11aTestSupport";

    public const string RepositoryReadPatternsProperty = ProjectItemPatterns.PatternsProperty;

    // SYA1004: the declared repository reads, one full path per item.
    public const string RepositoryReadsItem = "Sy11aTestRepositoryReads";

    public static readonly FrozenSet<string> PropertyNames =
        new[] { AnalyzersVersionProperty, TestSupportProperty, RepositoryReadPatternsProperty }.ToFrozenSet(StringComparer.Ordinal);

    public static readonly FrozenSet<string> ItemNames =
        new[] { RepositoryReadsItem }.ToFrozenSet(StringComparer.Ordinal);

    public static void RequireProperty(string name)
    {
        if (PropertyNames.Contains(name))
        {
            return;
        }

        throw new InvalidOperationException($"the property {name} is not in the recorded evaluation's name table (RecordedEvaluation, #1369)");
    }

    public static void RequireItem(string name)
    {
        if (ItemNames.Contains(name))
        {
            return;
        }

        throw new InvalidOperationException($"the item {name} is not in the recorded evaluation's name table (RecordedEvaluation, #1369)");
    }
}
