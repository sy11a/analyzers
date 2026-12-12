namespace Probe.SmallTests;

public sealed class NetworkTests
{
    private const int Port = 0;

    [Fact]
    public void Connect_to_the_host_listener_succeeds() => Assert.True(NetProbe.Connect(Port));
}
