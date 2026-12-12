namespace Sy11a.Deps.Inputs;

// The XML the gate could not read (case 0011 R-001): a project, props or
// solution text that `SafeXml` refused — a DTD, oversize, overdeep or
// malformed — carried in its own type, so a caller reports the unreadable
// file, label and reason in the message, without catching any other
// failure of the run.
internal sealed class TfmUnreadableException : Exception
{
    public TfmUnreadableException(string message)
        : base(message)
    {
    }

    public TfmUnreadableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
