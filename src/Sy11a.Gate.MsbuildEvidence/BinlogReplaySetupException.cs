namespace Sy11a.Gate.MsbuildEvidence;

// Thrown when MSBuildLocator cannot be brought up under the trusted root.
// Carries no state; the message is the SY-BUILDLOG finding's message.
public sealed class BinlogReplaySetupException : Exception
{
    public BinlogReplaySetupException()
    {
    }

    public BinlogReplaySetupException(string message)
        : base(message)
    {
    }

    public BinlogReplaySetupException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
