using Sy11a.Deps.Rules;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The version arithmetic of the host rules (0011 R-060): <c>X.Y.Z</c> of three plain non-negative integers and nothing
/// else; the channel is <c>X.Y</c>; an SDK's feature band is the hundreds of its patch.
/// </summary>
public sealed class HostVersionsTests
{
    [Fact]
    public void Three_plain_parts_parse()
    {
        bool parsed = HostVersions.TryParse("10.0.6", out Version version);

        Assert.True(parsed);
        Assert.Equal(new Version(10, 0, 6), version);
    }

    [Theory]
    [InlineData("10.0")]
    [InlineData("10.0.6.1")]
    [InlineData("10.0.6-rc.1")]
    [InlineData("v10.0.6")]
    [InlineData("-1.0.0")]
    [InlineData(" 10.0.6")]
    [InlineData("10.0.6 ")]
    [InlineData("10. 0.6")]
    [InlineData("+10.0.6")]
    [InlineData("10.0.")]
    [InlineData("..")]
    [InlineData("10.0.99999999999")]
    [InlineData("")]
    public void Any_other_form_does_not_parse(string text)
    {
        bool parsed = HostVersions.TryParse(text, out _);

        Assert.False(parsed);
    }

    [Theory]
    [InlineData("10.0.6", "10.0")]
    [InlineData("9.0.320", "9.0")]
    [InlineData("10.0.106", "10.0")]
    [InlineData("8.12.1", "8.12")]
    public void The_channel_is_the_major_and_the_minor(string text, string expected)
    {
        Assert.True(HostVersions.TryParse(text, out Version version));

        Assert.Equal(expected, HostVersions.ChannelOf(version));
    }

    [Theory]
    [InlineData("10.0.106", 1)]
    [InlineData("10.0.6", 0)]
    [InlineData("10.0.215", 2)]
    [InlineData("10.0.99", 0)]
    [InlineData("10.0.100", 1)]
    [InlineData("10.0.403", 4)]
    public void The_band_is_the_hundreds_of_the_patch(string text, int expected)
    {
        Assert.True(HostVersions.TryParse(text, out Version version));

        Assert.Equal(expected, HostVersions.BandOf(version));
    }
}
