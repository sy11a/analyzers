using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.SmallTests;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// Every SYA descriptor ends its message with a Fix clause and carries a description and a help link
/// (decisions W2, W3). The SYT and SYG descriptors are checked the same way in Sy11a.Analyzers.SmallTests.
/// </summary>
public sealed class FixClauseTests
{
    // 16 SYA ids (0001-0004, 0101-0106, 0201-0205, 0901) across the Architecture assembly.
    [Fact]
    public void EverySyaDescriptor_HasAFixClauseADescriptionAndAHelpLink()
        => FixClauseContract.AssertHolds(typeof(DependencyAnalyzer).Assembly, "SYA", minimumDistinctIds: 16, minimumDescriptors: 16);
}
