namespace Sy11a.Test.Tests;

public sealed class TestPyramidTests
{
    [Fact]
    public void Compute_CountsPerTier_InFixedOrder_WithSharesAndTargets()
    {
        TestPyramid pyramid = TestPyramid.Compute(
            [.. Enumerable.Repeat("medium", 2), .. Enumerable.Repeat("small", 7), "large"]);

        Assert.Equal(7, pyramid.Small.Count);
        Assert.Equal(2, pyramid.Medium.Count);
        Assert.Equal(1, pyramid.Large.Count);
        Assert.Equal("small", pyramid.Small.Name);
        Assert.Equal("medium", pyramid.Medium.Name);
        Assert.Equal("large", pyramid.Large.Name);
        Assert.Equal(70.0, pyramid.Small.Share.GetValueOrDefault(), 0.1);
        Assert.Equal(20.0, pyramid.Medium.Share.GetValueOrDefault(), 0.1);
        Assert.Equal(10.0, pyramid.Large.Share.GetValueOrDefault(), 0.1);
        Assert.Equal(TestPolicy.PyramidTargetSmall, pyramid.Small.TargetPercent);
        Assert.Equal(TestPolicy.PyramidTargetMedium, pyramid.Medium.TargetPercent);
        Assert.Equal(TestPolicy.PyramidTargetLarge, pyramid.Large.TargetPercent);
        Assert.Equal(70, pyramid.Small.TargetPercent);
        Assert.Equal(20, pyramid.Medium.TargetPercent);
        Assert.Equal(10, pyramid.Large.TargetPercent);
    }

    [Fact]
    public void Compute_CountsAbsentTiersAsZero()
    {
        TestPyramid pyramid = TestPyramid.Compute(["small", "small"]);

        Assert.Equal(0, pyramid.Medium.Count);
        Assert.Equal(0, pyramid.Large.Count);
        Assert.Equal(0.0, pyramid.Medium.Share ?? -1, 0.1);
        Assert.Equal(100.0, pyramid.Small.Share.GetValueOrDefault(), 0.1);
    }

    [Fact]
    public void Compute_GivesNullShares_ForEmptyInput_AndKeepsTheTargets()
    {
        TestPyramid pyramid = TestPyramid.Compute([]);

        Assert.Equal(0, pyramid.Small.Count + pyramid.Medium.Count + pyramid.Large.Count);
        Assert.Null(pyramid.Small.Share);
        Assert.Null(pyramid.Medium.Share);
        Assert.Null(pyramid.Large.Share);
        Assert.Equal(70, pyramid.Small.TargetPercent);
        Assert.Equal(20, pyramid.Medium.TargetPercent);
        Assert.Equal(10, pyramid.Large.TargetPercent);
    }

    [Theory]
    [InlineData("Small")]
    [InlineData("huge")]
    [InlineData("")]
    public void Compute_DoesNotCountAnUnknownTier_InATierOrTheTotal(string unknown)
    {
        TestPyramid pyramid = TestPyramid.Compute([unknown, "small", "medium"]);

        Assert.Equal(1, pyramid.Small.Count);
        Assert.Equal(1, pyramid.Medium.Count);
        Assert.Equal(0, pyramid.Large.Count);
        Assert.Equal(50.0, pyramid.Small.Share.GetValueOrDefault(), 0.1);
        Assert.Equal(50.0, pyramid.Medium.Share.GetValueOrDefault(), 0.1);
    }
}
