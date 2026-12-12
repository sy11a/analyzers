namespace Sy11a.Gate.MsbuildEvidence;

// Marker exception raised by Replayer.ReplayCore when the SDK's binlog reader
// hits a binlog whose file format is newer than this SDK can read. Caught by
// Replayer.ReplayAsync as a distinct path so the general exception handling in
// ReplayAsync does not relabel a PlatformNotSupportedException (e.g. from an
// MSBuild subscribe call) as a format mismatch.
public sealed class BinlogFormatTooNewException : Exception
{
    public BinlogFormatTooNewException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
