namespace Sy11a.Deps.Mirror;

// The outcome of downloading one source (case 0011 R-020): either the
// sidecar of the bytes the store just committed, or the reason the mirror
// still holds what it held. A closed pair, because these are the only two
// answers a download has, and records, because the answer is data with
// value equality. `FetchAsync` never throws one of these past the caller:
// everything the network, the disk or the document can do wrong arrives as
// a `Failed`, and only the caller's own cancellation escapes as an
// exception.
internal abstract record MirrorFetch
{
    private protected MirrorFetch()
    {
    }

    // The bytes are on disk, the sidecar vouches for them beside the data
    // file, and the previous copy is gone.
    internal sealed record Fetched(MirrorSidecar Sidecar) : MirrorFetch;

    // The download did not happen: a redirect the plan does not allow, a
    // status that is not a success, a body over the cap, a document that is
    // not JSON, or the network's or the disk's own message. The store is
    // left fails closed: either the previous data file and sidecar exactly
    // as they were, or — when the commit's second rename failed — a pair
    // that reads unreadable until the next update.
    internal sealed record Failed(string Reason) : MirrorFetch;
}
