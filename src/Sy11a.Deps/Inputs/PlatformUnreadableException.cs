namespace Sy11a.Deps.Inputs;

// The platform the gate could not read (case 0011 R-060): a listing
// command that could not start, outlived its deadline, exited non-zero,
// answered nothing, or answered a line that is not the shape dotnet
// writes. Its own type, so a caller reports the unreadable platform
// without catching any other failure of the run.
internal sealed class PlatformUnreadableException : Exception
{
    public PlatformUnreadableException(string message)
        : base(message)
    {
    }

    public PlatformUnreadableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
