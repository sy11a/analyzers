using System.Text.Json;

namespace Sy11a.Deps.Mirror;

// The outcome of the store's bound read (review 1.2-r2, item N2): the
// `MirrorRead` verdict of the pair, and — only with `Present` — the
// document of the very bytes the sidecar vouches for, parsed from the one
// read that was checked. A class and not a record because the document is
// a resource the caller owns while it reads the data: `MirrorDocument` is
// IDisposable, so the `using` that owns the verdict owns the document too,
// and a missing or unreadable source carries nothing to dispose.
internal sealed class MirrorDocument(MirrorRead read, JsonDocument? document) : IDisposable
{
    // The verdict of the checked pair: the answer `MirrorStore.Read` gives
    // for the same source, with the sidecar when the pair is present.
    public MirrorRead Read { get; } = read;

    // The document of the bytes the sidecar vouches for, null unless the
    // verdict is `Present`.
    public JsonDocument? Document { get; } = document;

    public void Dispose() => Document?.Dispose();
}
