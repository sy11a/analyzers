using Sy11a.Deps.Rules;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The moniker arithmetic of SYV0022 (0011 R-062, plan ruling "Target frameworks without a build"): which channel a target
/// framework moniker names, which monikers name none on purpose, and which the gate does not know.
/// </summary>
public sealed class TfmChannelsTests
{
    [Theory]
    [InlineData("net5.0", "5.0")]
    [InlineData("net8.0", "8.0")]
    [InlineData("net10.0", "10.0")]
    [InlineData("net10.1", "10.1")]
    [InlineData("NET8.0", "8.0")]
    [InlineData("net8.0-windows", "8.0")]
    [InlineData("net8.0-windows10.0.19041", "8.0")]
    [InlineData("net8.0-windows10.0.19041.0", "8.0")]
    [InlineData("net9.0-ios18.0", "9.0")]
    [InlineData("net9.0-android", "9.0")]
    [InlineData("netcoreapp3.1", "3.1")]
    [InlineData("netcoreapp2.1", "2.1")]
    [InlineData("NetCoreApp3.1", "3.1")]
    [InlineData("netcoreapp10.0", "10.0")]
    public void A_moniker_that_names_a_channel_gives_its_major_dot_minor(string moniker, string channel)
    {
        TfmChannel read = TfmChannels.ChannelOf(moniker);

        Assert.True(read.Recognised);
        Assert.Equal(channel, read.Channel);
    }

    [Theory]
    [InlineData("netstandard2.0")]
    [InlineData("netstandard2.1")]
    [InlineData("NETSTANDARD2.0")]
    [InlineData("net48")]
    [InlineData("net472")]
    [InlineData("net20")]
    [InlineData("net40")]
    [InlineData("net45")]
    [InlineData("net461")]
    [InlineData("net481")]
    public void A_moniker_of_a_world_the_gate_does_not_date_is_recognised_and_names_no_channel(string moniker)
    {
        TfmChannel read = TfmChannels.ChannelOf(moniker);

        Assert.True(read.Recognised);
        Assert.Null(read.Channel);
    }

    [Theory]
    [InlineData("")]
    [InlineData("foo")]
    [InlineData("monoandroid")]
    [InlineData("net")]
    [InlineData("net4")]
    [InlineData("net19")]
    [InlineData("net11")]
    [InlineData("net99")]
    [InlineData("net100")]
    [InlineData("net482")]
    [InlineData("net500")]
    [InlineData("net1234")]
    [InlineData("net0")]
    [InlineData("net2000")]
    [InlineData("net4.8")]
    [InlineData("net1.0")]
    [InlineData("net8.")]
    [InlineData("net8.0-")]
    [InlineData("net.0")]
    [InlineData("net8.x")]
    [InlineData("net8.0.1")]
    [InlineData("net+8.0")]
    [InlineData("net8.+1")]
    [InlineData("net99999999999.0")]
    [InlineData("net8.0-windows10.")]
    [InlineData("net8.0-windows10..0")]
    [InlineData("net8.0-windows.10")]
    [InlineData("netcoreapp")]
    [InlineData("netcoreapp3")]
    [InlineData("netcoreapp3.")]
    [InlineData("netcoreapp.1")]
    [InlineData("netcoreapp3.x")]
    [InlineData("net٨.0")]
    [InlineData("net8.٠")]
    public void A_moniker_in_a_shape_the_gate_does_not_know_is_unrecognised_and_names_no_channel(string moniker)
    {
        TfmChannel read = TfmChannels.ChannelOf(moniker);

        Assert.False(read.Recognised);
        Assert.Null(read.Channel);
    }

    [Theory]
    [InlineData("net100")]
    [InlineData("net400")]
    [InlineData("net5")]
    [InlineData("net4811")]
    public void A_framework_number_no_framework_shipped_is_not_recognised(string moniker)
    {
        TfmChannel read = TfmChannels.ChannelOf(moniker);

        Assert.False(read.Recognised);
        Assert.Null(read.Channel);
    }
}
