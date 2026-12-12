namespace Probe.LargeTests;

public sealed class PlainTests
{
    [Fact]
    public void Add_sums_both_operands() => Assert.Equal(4, Calculator.Add(2, 2));
}
