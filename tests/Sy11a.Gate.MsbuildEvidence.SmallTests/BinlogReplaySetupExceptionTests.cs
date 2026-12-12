namespace Sy11a.Gate.MsbuildEvidence.SmallTests;

// The setup exception's message is the SY-BUILDLOG finding's text, so every constructor must keep it.
public sealed class BinlogReplaySetupExceptionTests
{
    [Fact]
    public void Default_HasNoInnerException()
    {
        BinlogReplaySetupException exception = new();

        Assert.Null(exception.InnerException);
        _ = Assert.IsType<Exception>(exception, exactMatch: false);
    }

    [Fact]
    public void WithAMessage_KeepsTheMessage()
    {
        BinlogReplaySetupException exception = new("no SDK under /x");

        Assert.Equal("no SDK under /x", exception.Message);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public void WithAMessageAndAnInnerException_KeepsBoth()
    {
        InvalidOperationException inner = new("boom");

        BinlogReplaySetupException exception = new("setup failed", inner);

        Assert.Equal("setup failed", exception.Message);
        Assert.Same(inner, exception.InnerException);
    }
}
