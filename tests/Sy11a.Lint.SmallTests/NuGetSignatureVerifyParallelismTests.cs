using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1368 C4a: how many signature verifies a run starts at once - the host's processor count, at least one and at most four.
/// </summary>
public sealed class NuGetSignatureVerifyParallelismTests
{
    [Fact]
    public void Parallelism_IsTheProcessorCountBetweenOneAndFour()
    {
        int parallelism = NuGetSignatureVerify.Parallelism;

        Assert.InRange(parallelism, 1, 4);
        Assert.Equal(Math.Clamp(Environment.ProcessorCount, 1, 4), parallelism);
    }
}
