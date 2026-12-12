using Sy11a.Docs.Repository;

namespace Sy11a.Docs.Rules;

// The files of the repository that a path resolves to: the path of the
// file and its bytes or its text.
//
// A path is resolved first: a symlink is read by the file it points at,
// and a path that resolves to nothing holds no file to read. A gitlink, a
// dangling link and a link that leaves the repository resolve to nothing.
//
// Only a regular file is read: the index holds no other file the harness
// would read.
//
// The text is the bytes as UTF-8 with a byte order mark dropped, and the
// line endings as the file holds them.
internal static class ResolvedFiles
{
    // The bytes of the file the path resolves to, and the path of it. The
    // path and the bytes are null when the path holds no file to read.
    // The bytes are the memory of the file's bytes and their own length
    // (a blob is handed over where it lies, #1246, m9).
    public static async Task<(string? Path, ReadOnlyMemory<byte>? Bytes)> ReadBytesAsync(
        RepositorySnapshot snapshot,
        string path,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(path);

        ResolvedFile resolved = await SymlinkResolver
            .ResolveAsync(snapshot, path, linkTexts: null, ct)
            .ConfigureAwait(false);

        string? target = resolved.Path;
        if (target is null)
        {
            // The path resolves to no file: a gitlink, a dangling link or
            // a link that leaves the repository.
            return (null, null);
        }

        if (!snapshot.TryGetEntry(target, out IndexEntry? entry) || !entry.IsRegular)
        {
            // Only a regular file is read.
            return (null, null);
        }

        ReadOnlyMemory<byte> bytes = await snapshot.ReadBytesAsync(entry, ct).ConfigureAwait(false);
        return (target, bytes);
    }

    // The text of the file the path resolves to, and the path of it. The
    // path and the text are null when the path holds no file to read.
    //
    // The text is the bytes as UTF-8 with a byte order mark dropped: the
    // harness reads no mark, and the mark is no character of the file.
    public static async Task<(string? Path, string? Text)> ReadTextAsync(
        RepositorySnapshot snapshot,
        string path,
        CancellationToken ct)
    {
        (string? resolved, ReadOnlyMemory<byte>? bytes) = await ReadBytesAsync(snapshot, path, ct).ConfigureAwait(false);
        if (resolved is null || bytes is null)
        {
            return (null, null);
        }

        return (resolved, GitCli.DecodeUtf8(bytes.Value));
    }
}
