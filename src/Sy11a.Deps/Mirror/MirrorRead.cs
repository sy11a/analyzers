namespace Sy11a.Deps.Mirror;

// The outcome of reading one source of the mirror (case 0011 R-022). The
// kinds are closed because the three ways a source can be read are the
// three ways the gate reports it: missing and unreadable are SYV-MIRROR
// with the source named, and only a present one is data the rules may read.
// Records, because the reader's answer is data with value equality, and a
// closed hierarchy, because a fourth kind would be a fourth way to answer.
internal abstract record MirrorRead
{
    private protected MirrorRead()
    {
    }

    // Neither the data file nor its sidecar is there: `mirror update` has
    // not run, or did not get this far.
    internal sealed record Missing : MirrorRead;

    // The pair is there but does not vouch for its data: the sidecar is
    // malformed, its url is another source's, or the size or hash of the
    // data file no longer matches what the sidecar recorded.
    internal sealed record Unreadable(string Reason) : MirrorRead;

    // The pair is there and matches; the sidecar is the truth about the
    // bytes (fetched at, size, hash).
    internal sealed record Present(MirrorSidecar Sidecar) : MirrorRead;
}
