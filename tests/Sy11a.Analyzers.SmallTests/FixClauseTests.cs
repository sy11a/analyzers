using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Policy;
using Sy11a.Analyzers.TestGate;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// Every SYT and SYG descriptor ends its message with a Fix clause and carries a description and a help link
/// (decisions W2, W3). The SYA descriptors are checked the same way in Sy11a.Arch.SmallTests.
/// </summary>
public sealed class FixClauseTests
{
    // 10 SYT ids in the TestGate assembly, 11 descriptors (SYT0010 is held by 2).
    [Fact]
    public void EverySytDescriptor_HasAFixClauseADescriptionAndAHelpLink()
        => FixClauseContract.AssertHolds(typeof(TestTierAnalyzer).Assembly, "SYT", minimumDistinctIds: 10, minimumDescriptors: 11);

    // 1 SYG id (SYG0001) held by 3 descriptors in the Policy assembly.
    [Fact]
    public void EverySygDescriptor_HasAFixClauseADescriptionAndAHelpLink()
        => FixClauseContract.AssertHolds(typeof(GeneratedLookingCodeAnalyzer).Assembly, "SYG", minimumDistinctIds: 1, minimumDescriptors: 3);

    [Fact]
    public void TheContract_NamesTheDescriptorIdAndWhatIsMissing()
    {
        DiagnosticDescriptor bad = new(
            id: "SYT9999",
            title: "title",
            messageFormat: "no clause, add a pragma",
            category: "Test",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "tell them to suppress it");

        List<string> violations = FixClauseContract.Violations([bad]);

        Assert.All(violations, v => Assert.StartsWith("SYT9999: ", v, StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("no \". Fix: \" clause", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("HelpLinkUri is empty", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("MessageFormat contains \"pragma\"", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("Description contains \"suppress\"", StringComparison.Ordinal));
    }
}
