namespace Sy11a.Docs.Repository;

// The bound of the listing of #781 was passed: the directory links of
// the repository list more paths or more characters of them than the
// gate walks, or their target texts hold more bytes than the gate
// reads. The check reports it as the SY-LINKS tool problem, and the
// run stops with exit 2.
internal sealed class LinkedPathsLimitException : Exception
{
    public LinkedPathsLimitException()
    {
    }

    public LinkedPathsLimitException(string message)
        : base(message)
    {
    }

    public LinkedPathsLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
