using System.Globalization;

namespace Sy11a.Gate.GitProcess;

// The object-level reads of a repository (case 0011): a revision
// resolved to a commit id, a commit's tree listed as entries, and one
// blob's content read as text or as the bytes it holds - every read on
// BoundedGit, so every
// answer is bounded by a deadline and a byte cap and fails closed as
// GitReadException. What a caller passes is refused before git runs
// unless it has the shape the read expects, so no value a repository
// or a caller hands over can reach git as an option.
public static class GitObjects
{
    // rev-parse --verify answers one object id or nothing; a few KiB is
    // far past any honest answer and still bounds a broken one.
    private const long OidCapBytes = 4096;

    // The commit a revision names, as its full object id: `rev-parse
    // --verify --end-of-options <revision>^{commit}`, so the revision
    // is read as a revision - never as an option - and an annotated tag
    // peels to its commit. The revision is refused up front when it
    // starts like an option or holds a control character (n6: execve
    // truncates at NUL, so the ^{commit} suffix would be lost). The
    // trimmed answer must be a 40- or 64-hex-digit id; anything else,
    // an empty answer included, is refused: the gate does not guess
    // which object git meant.
    public static async Task<string> ResolveCommitAsync(string root, string revision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        if (revision is ['-', ..])
        {
            throw new ArgumentException(
                $"revision must be a revision, got {BoundedGit.Sanitized(revision)}", nameof(revision));
        }

        if (revision.Any(static c => char.IsControl(c)))
        {
            throw new ArgumentException(
                "revision must not contain control characters, got "
                + BoundedGit.Sanitized(revision), nameof(revision));
        }

        string[] arguments = ["rev-parse", "--verify", "--end-of-options", revision + "^{commit}"];
        string output = await BoundedGit.RunTextAsync(root, arguments, OidCapBytes, deadline: null, ct)
            .ConfigureAwait(false);

        string oid = output.Trim();
        if (!LsTreeEntry.IsOid(oid))
        {
            throw new GitReadException(
                $"{BoundedGit.CommandText(arguments)} answered '{BoundedGit.Sanitized(oid)}', which is not an object id");
        }

        return oid;
    }

    // Every entry of the commit's tree, recursively, repository-relative:
    // `ls-tree -r -l -z --full-tree <oid>`, so paths print raw - no
    // quoting - behind a NUL, the whole listing stays under maxBytes,
    // and neither a prefix nor a sparse checkout moves a path. The oid
    // must already be a full object id, and an entry that does not
    // parse fails the whole listing - an entry is never skipped. The
    // listing is one strict UTF-8 decode (m8 + git-track M5): one
    // non-UTF-8 path anywhere in the tree fails the whole listing, by
    // design - the gate fails closed, it never reports on a tree it
    // read only partly.
    public static async Task<IReadOnlyList<GitTreeEntry>> ListTreeAsync(
        string root,
        string commitOid,
        long maxBytes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(commitOid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (!LsTreeEntry.IsOid(commitOid))
        {
            throw new ArgumentException(
                $"commit oid must be a full object id, got {BoundedGit.Sanitized(commitOid)}", nameof(commitOid));
        }

        string[] arguments = ["ls-tree", "-r", "-l", "-z", "--full-tree", commitOid];
        string output = await BoundedGit.RunTextAsync(root, arguments, maxBytes, deadline: null, ct)
            .ConfigureAwait(false);

        return EntriesOf(arguments, output);
    }

    // The -z listing as entries: every NUL-terminated record parsed by
    // the one ls-tree entry parser, a record that does not have the
    // shape git writes failing the read instead of being skipped -
    // what is not understood is not listed.
    private static IReadOnlyList<GitTreeEntry> EntriesOf(string[] arguments, string output)
    {
        string[] records = output.Split('\0');
        List<GitTreeEntry> entries = [];
        for (int i = 0; i < records.Length; i++)
        {
            // Only the empty record after the final NUL is skipped (n1):
            // git ends the listing with one NUL and never writes \0\0,
            // so an empty record anywhere else is an answer that does
            // not parse - the read fails, an entry is never invented.
            string record = records[i];
            if (record.Length is 0)
            {
                if (i != records.Length - 1)
                {
                    throw new GitReadException(
                        $"{BoundedGit.CommandText(arguments)} answered an empty entry before the end");
                }

                continue;
            }

            if (!LsTreeEntry.TryReadLong(record, out LsTreeEntry.LsTreeFields fields))
            {
                throw new GitReadException(
                    $"{BoundedGit.CommandText(arguments)} answered an entry that does not parse: {BoundedGit.Sanitized(record)}");
            }

            entries.Add(new GitTreeEntry(fields.Mode, EntryTypeOf(fields.Type), fields.Oid, fields.Size, fields.Path));
        }

        return entries;
    }

    // One blob's content as UTF-8 text, read by object id - never by
    // `<rev>:<path>`, so the path plays no part in what git resolves.
    // The entry is judged before git runs: a symbolic link or a
    // gitlink, a non-blob, an entry without a size and a blob over the
    // limit are refused outright, and the read's stdout cap is the same
    // limit, so a listing whose size lied fails closed too. The decode
    // is strict: a blob that is not UTF-8 is a failed read; one leading
    // U+FEFF goes after the decode (m6).
    public static async Task<string> ReadBlobTextAsync(
        string root,
        GitTreeEntry entry,
        long maxBytes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        string[] arguments = BlobArguments(entry, maxBytes);

        string text = await BoundedGit.RunTextAsync(root, arguments, maxBytes, deadline: null, ct).ConfigureAwait(false);
        return WithoutByteOrderMark(text);
    }

    // The arguments of the blob read, after the entry is judged: an
    // entry that is not a blob of the repository is refused before git
    // runs, and the cap of the read is the cap of the blob. The
    // judgments themselves are EnsureBlobReadable's, shared with the
    // batched reader (GitObjectBatch), which refuses the same entries
    // with the same words before it writes its request.
    internal static string[] BlobArguments(GitTreeEntry entry, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(entry);
        EnsureBlobReadable(entry, maxBytes);
        string[] arguments = ["cat-file", "blob", entry.Oid];
        return arguments;
    }

    // The judgments one blob read makes before git runs: the entry's
    // object id must have the full shape the reads resolve, a symbolic
    // link (mode 120000) and a gitlink (160000) are refused (m5) - the
    // link's "content" is its target path, and a checkout would follow
    // it - possibly to a file outside the repository - so the gate must
    // not report on it as file content -, a non-blob is refused, and a
    // blob with no size or over `maxBytes` is refused before the read.
    // One wording for both readers, so a refusal does not change its
    // name with the reader that made it.
    internal static void EnsureBlobReadable(GitTreeEntry entry, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (!LsTreeEntry.IsOid(entry.Oid))
        {
            throw new ArgumentException(
                $"entry oid must be a full object id, got {BoundedGit.Sanitized(entry.Oid)}", nameof(entry));
        }

        if (entry.Mode is "120000" or "160000")
        {
            throw new GitReadException(
                $"{ShownPath(entry)}: a symbolic link is not read as file content");
        }

        if (entry.Type is not GitTreeEntryType.Blob)
        {
            throw new GitReadException($"{ShownPath(entry)}: not a blob");
        }

        if (entry.Size is not { } size)
        {
            throw new GitReadException(string.Create(
                CultureInfo.InvariantCulture, $"{ShownPath(entry)}: size unknown, over the limit of {maxBytes} bytes"));
        }

        // The last guard inverted, so the throw ends the method (RCS1208).
        if (size <= maxBytes)
        {
            return;
        }

        throw new GitReadException(string.Create(
            CultureInfo.InvariantCulture, $"{ShownPath(entry)}: {size} bytes, over the limit of {maxBytes} bytes"));
    }

    // The entry's path as a failure may name it: through the one
    // sanitiser (m7), because the repository chooses the bytes.
    private static string ShownPath(GitTreeEntry entry) => BoundedGit.Sanitized(entry.Path);

    // One leading U+FEFF goes after the strict decode (m6 + git-track
    // M4): the files read here are written by editors that start a
    // UTF-8 file with a BOM (Visual Studio writes csproj and props with
    // one), and an XML reader refuses it as content. Exactly one - a
    // UTF-16 or other non-UTF-8 encoding never reaches this far, the
    // strict decode refuses it first.
    private static string WithoutByteOrderMark(string text)
        => text is ['\uFEFF', ..] ? text[1..] : text;

    // One parsed type as its public kind. An unknown type cannot come
    // out of TryReadLong; it is still a failed read, never a commit
    // (n2) - a kind the caller reads as "submodule" must be one git
    // actually printed.
    private static GitTreeEntryType EntryTypeOf(LsTreeType type)
    {
        return type switch
        {
            LsTreeType.Blob => GitTreeEntryType.Blob,
            LsTreeType.Tree => GitTreeEntryType.Tree,
            LsTreeType.Commit => GitTreeEntryType.Commit,
            _ => throw new GitReadException($"a tree entry has the unknown type {type}"),
        };
    }
}
