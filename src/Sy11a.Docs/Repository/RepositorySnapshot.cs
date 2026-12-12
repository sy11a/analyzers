using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Docs.Repository;

// The read-only view of a repository that the rules of case 0009 see: the
// files the git index tracks, with the modes the index holds. Nothing here
// reads the disk directly, so a clone with core.symlinks=false is judged by
// its index (S-1) and an untracked or ignored file is not an AI item
// (R-005).
internal sealed class RepositorySnapshot
{
    // The attributes that are not those of a regular file: a device (where
    // the runtime reports one), a directory and a link. A regular file
    // carries none of them, so the mask of a regular file is empty
    // (FileAttributes.Normal, which a regular file carries on Windows, is
    // a flag of its own and is not one of these).
    private const FileAttributes NotARegularFile = FileAttributes.Device | FileAttributes.Directory | FileAttributes.ReparsePoint;

    // The most bytes a link blob is read for (#781): PATH_MAX. A target
    // longer than any path a system follows names no place, so the link
    // that holds one is a link to no tracked directory and adds
    // nothing; past this bound the bytes of the blob are dropped, not
    // kept.
    internal const int MaxLinkTargetBytes = 4096;

    // The most bytes the link blobs of one listing hold as a whole
    // (#781): a bound of its own, apart from the character bound of
    // the walk, for the texts of the targets are what the reads hold —
    // one text per distinct object id — and no count of the paths
    // spelled bounds them. The bytes are counted while the blobs are
    // read, so the bound caps the memory the texts hold; past it the
    // run stops as the SY-LINKS tool problem, for the listing is
    // never cut.
    internal const int MaxLinkTargetTotalBytes = 33_554_432;

    // The reserved device names of Win32 (#827): the names a Windows
    // system opens as a device and not as a file. A path of the index
    // that ends in one of them names no file, on any system, so the
    // gate reads such an entry from the blob the index names.
    private static readonly string[] _reservedDeviceNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    // The console buffers of Win32 (#827): `CONIN$` and `CONOUT$` are
    // the console input and the console output of a process, and git
    // refuses them beside the device names above. They have no
    // extension form — `CONIN$.txt` is a legal file — so the whole
    // name is compared and not the name before a dot.
    private static readonly string[] _reservedConsoleNames =
    [
        "CONIN$", "CONOUT$",
    ];

    private readonly Dictionary<string, IndexEntry> _byPath;

    // The same dictionary, asked with spans of a path: a caller that
    // walks the prefixes of a long path looks each prefix up without a
    // copy of every one of them (#781). The lookup shares the
    // dictionary and its ordinal comparer; nothing is held apart from
    // them.
    private readonly Dictionary<string, IndexEntry>.AlternateLookup<ReadOnlySpan<char>> _byPathSpan;

    private readonly HashSet<string> _directories;

    // The same set, asked with spans of a path: a caller that walks
    // the prefixes of a long path asks about every prefix of it
    // without a string copy of one, and a hit hands back the stored
    // string itself, the one instance the snapshot holds (#781).
    private readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> _directoriesSpan;

    // The listing of the files below the tracked directory links of the
    // repository (#781), built once by LoadLinkedAsync: null until the
    // listing is built.
    private LinkedPaths? _linked;

    // The target texts of every symlink of the index, read once per run
    // through the one batch of ReadLinkTargetsAsync (#781, #901): the
    // listing of the linked paths and the walk of the instructions entries
    // resolve their links through this one read, so no reader starts a
    // process per link, and the bytes of the texts are counted into
    // MaxLinkTargetTotalBytes once per run, not once per reader. The check
    // reads the repository in one step after another, so the field needs
    // no guard of its own.
    private IReadOnlyDictionary<string, string>? _linkTexts;

    private RepositorySnapshot(string root, IReadOnlyList<IndexEntry> entries)
    {
        Root = root;
        Entries = entries;

        _byPath = [with(StringComparer.Ordinal)];
        _byPathSpan = _byPath.GetAlternateLookup<ReadOnlySpan<char>>();
        _directories = [with(StringComparer.Ordinal)];
        _directoriesSpan = _directories.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (IndexEntry entry in entries)
        {
            _byPath[entry.Path] = entry;
            AddDirectories(entry.Path);
        }
    }

    // The root of the repository, as git named it.
    public string Root { get; }

    // Every entry of the index, sorted by path.
    public IReadOnlyList<IndexEntry> Entries { get; }

    // The files below tracked directory links, listed once per run
    // (#781) by LoadLinkedAsync. A host that reads the listing before
    // it was built gets this failure, not the empty listing: an empty
    // one would hide every linked path without an error at all.
    public LinkedPaths Linked
    {
        get
        {
            return _linked ?? throw new InvalidOperationException(
                "The listing of the files below the tracked directory links was not built; the run builds it before the rules read the repository (#781).");
        }
    }

    // The snapshot of the repository that holds the start directory. The
    // start directory may be a subdirectory of the repository; the root of
    // the repository is what git reports, and the paths of the index are
    // relative to it.
    //
    // A directory that is not a repository has no snapshot: git says so and
    // the failure is a GitCliException.
    //
    // A repository whose root git named has a snapshot only when its index
    // can be listed: a listing that fails, or one that holds an entry git
    // printed in no known form, ends in a RepositoryRootException that
    // carries the root git named (#834) — the root of the run is known even
    // when the index cannot be listed. A root git names that does not hold
    // the start directory is no root of the check either (#1005): the
    // failure is the same.
    public static async Task<RepositorySnapshot> LoadAsync(string startDirectory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(startDirectory);

        GitCli startCli = new(startDirectory);
        string rootOutput = await startCli.RunAsync(["rev-parse", "--show-toplevel"], ct).ConfigureAwait(false);
        string root = rootOutput.TrimEnd('\r', '\n');
        if (root.Length is 0)
        {
            throw new GitCliException(["rev-parse", "--show-toplevel"], "git named no repository root.");
        }

        // A `.git` gitfile can name any directory as the worktree's root
        // (`core.worktree`), and a root the start directory is not in is no
        // root of the check: the report would live under it and the walk of
        // the links would follow links above the true root (#1005). Such a
        // root is what no root at all is: the failure the unknown root
        // reports, before the listing runs.
        //
        // Containment is the contract here, no more: a gitfile crafted to
        // name a strict ancestor of the start directory still passes the
        // guard; the tighter shape - the root must be the ancestor that
        // holds the `.git` entry - is a later round (noted on the issue).
        if (!RootHoldsStartDirectory(startDirectory, root))
        {
            throw new GitCliException(
                ["rev-parse", "--show-toplevel"],
                "git named a repository root that does not hold the start directory.");
        }

        List<IndexEntry> entries;
        try
        {
            // The listing runs in the root of the repository: git prints the
            // paths of the index relative to the directory it runs in, and the
            // paths of the snapshot are relative to the root.
            GitCli rootCli = new(root);
            string listing = await rootCli.RunAsync(["ls-files", "-s", "-z"], ct).ConfigureAwait(false);
            entries = ParseEntries(listing);
        }
        catch (Exception ex) when (ex is GitCliException or InvalidDataException)
        {
            // The root is known and the index is not: the failure carries the
            // root, so the run knows the root of the repository even though
            // the index cannot be listed (#834).
            throw new RepositoryRootException(root, ex);
        }

        entries.Sort(static (left, right) => string.CompareOrdinal(left.Path, right.Path));

        return new RepositorySnapshot(root, entries);
    }

    // Builds the listing of the files below the tracked directory links
    // of the repository (#781) once: a second call is a no-op. The build
    // is not part of LoadAsync: a bound passed or a blob that cannot be
    // read is a problem of a root the check knows, and the check reports
    // it as the SY-LINKS tool problem; the load itself fails on the
    // listing of the index, and that failure names the root git named
    // (#834).
    public async Task LoadLinkedAsync(CancellationToken ct)
    {
        if (_linked is not null)
        {
            return;
        }

        _linked = await LinkedPaths.BuildAsync(this, ct).ConfigureAwait(false);
    }

    // The entry of the index at the path, or null when the index holds none.
    // The path is relative to the root of the repository, with '/' between
    // the segments.
    public bool TryGetEntry(string path, [MaybeNullWhen(false)] out IndexEntry entry)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (_byPath.TryGetValue(path, out IndexEntry? found))
        {
            entry = found;
            return true;
        }

        entry = null;
        return false;
    }

    // The entry of the index at the path given as a span of it, with
    // the answer of the lookup by string: the walk over the prefixes
    // of a path asks with every prefix of it, and a span names every
    // prefix without a string copy of one (#781).
    public bool TryGetEntry(ReadOnlySpan<char> path, [MaybeNullWhen(false)] out IndexEntry entry)
        => _byPathSpan.TryGetValue(path, out entry);

    // True when the index tracks the path itself: a file, a symbolic link or
    // a submodule. The comparison is ordinal, so the answer is the same on
    // every system (the same rule as ISettingsRepository.Exists).
    public bool IsTracked(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _byPath.ContainsKey(path);
    }

    // True when the index tracks files under the path: the path is a
    // directory of the repository.
    public bool IsTrackedDirectory(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return IsTrackedDirectory(path.AsSpan());
    }

    // The same question with a span of the path, asked without a copy
    // of one (#781).
    public bool IsTrackedDirectory(ReadOnlySpan<char> path)
    {
        ReadOnlySpan<char> directory = path.TrimEnd('/');
        if (directory.Length is 0)
        {
            // The root of the repository is a directory when the index holds
            // anything at all.
            return _byPath.Count > 0;
        }

        return _directoriesSpan.Contains(directory);
    }

    // The tracked directory the path names, as the string the snapshot
    // itself stores for it, or false when the path is no directory of
    // the repository (#781). The answer is looked up through the same
    // alternate span view the entries use, so a caller that walks the
    // prefixes of a path asks without a string copy of one — and a hit
    // hands back the stored instance, not a copy of it: the caller
    // that holds the answer for every link of the index holds one
    // string per directory in all. The root of the repository (a
    // directory with no name of its own) names the empty string, the
    // one instance every caller shares.
    public bool TryGetTrackedDirectory(ReadOnlySpan<char> path, [MaybeNullWhen(false)] out string directory)
    {
        ReadOnlySpan<char> trimmed = path.TrimEnd('/');
        if (trimmed.Length is 0)
        {
            if (_byPath.Count is 0)
            {
                directory = null;
                return false;
            }

            directory = string.Empty;
            return true;
        }

        return _directoriesSpan.TryGetValue(trimmed, out directory);
    }

    // The entry of the index at the first prefix of the path that matches:
    // the prefixes of the path at the '/' boundaries are looked at from
    // the shortest one to the longest, and the first one whose entry
    // matches is the answer. The length of the prefix that matched is
    // named beside it, so a caller that needs the part of the path below
    // it takes it from there.
    //
    // The scan stops at the first prefix that is neither a tracked
    // directory nor a match: the parent of a submodule is always a
    // tracked directory, so past that prefix no longer one matches
    // either.
    //
    // The prefixes are looked up as spans of the path, so no prefix of it
    // is copied for its lookup, and the answer is the entry the snapshot
    // holds, with the path the snapshot holds (#781).
    public bool TryGetPrefixEntry(
        string path,
        Func<IndexEntry, bool> match,
        [MaybeNullWhen(false)] out IndexEntry entry,
        out int prefixLength)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(match);

        for (int at = 0; at < path.Length; at++)
        {
            if (path[at] != '/')
            {
                continue;
            }

            ReadOnlySpan<char> prefix = path.AsSpan(0, at);
            if (TryGetEntry(prefix, out IndexEntry? found) && match(found))
            {
                entry = found;
                prefixLength = at;
                return true;
            }

            if (!IsTrackedDirectory(prefix))
            {
                // The parent of a submodule and the parent of a link are
                // tracked directories: a prefix that is neither one nor a
                // match has no longer prefix that matches either.
                break;
            }
        }

        entry = null;
        prefixLength = 0;
        return false;
    }

    // The text of a tracked file: its bytes as UTF-8, the BOM dropped,
    // for the working tree and the blob alike. A file of the working
    // tree is decoded as UTF-8 like the blob; File.ReadAllTextAsync would
    // have sniffed a UTF-16/32 BOM of it as well.
    public async Task<string> ReadTextAsync(IndexEntry entry, CancellationToken ct)
        => GitCli.DecodeUtf8(await ReadBytesAsync(entry, ct).ConfigureAwait(false));

    // The bytes of a tracked file, as the gate sees it: the memory of the
    // bytes and their own length - a blob is the buffer the runner
    // collected it in, handed over where the bytes lie (#1246, m9), and a
    // working-tree file is read into an array of its own.
    //
    // A regular file is read from the working tree: that is the file an
    // agent reads. It is read only when the path of the entry is one the
    // gate may follow onto the disk (IsSafeIndexPath), when the full path
    // of it, computed once, lies under the root of the repository and
    // names the path of the index segment for segment, when the path on
    // disk holds no link and the file is there as a regular file: the
    // checkout is untrusted, and a link in the file itself or in a
    // directory above it (a typechange in the working tree, or the name
    // of a link that a file system without case matches) would make the
    // read leave the repository. Such a file, a path whose full path does
    // not name the index path segment for segment, a path that holds no
    // regular file (a directory, a device), and a file the index tracks
    // but the working tree does not hold (deleted, or never checked out),
    // are read from the blob the index names, so the gate still judges
    // the tracked content.
    //
    // The open uses the full path that FullPathUnderRoot checked, and no other.
    //
    // An empty file of the working tree is judged as the empty file it is:
    // it is not opened, and the blob is not read.
    //
    // A symbolic link is never read from the disk: on a clone with
    // core.symlinks=false the file on disk holds the target of the link as
    // text (nine bytes), and the gate must see the link the index holds
    // (S-1). The target is the content of the blob the index names.
    public async Task<ReadOnlyMemory<byte>> ReadBytesAsync(IndexEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.IsSymlink)
        {
            return await new GitCli(Root)
                .RunBytesAsync(["cat-file", "blob", entry.ObjectId], ct)
                .ConfigureAwait(false);
        }

        if (!entry.IsRegular)
        {
            throw new InvalidOperationException(
                "The path '" + entry.Path + "' is not a regular file of the repository (index mode " + entry.Mode + ").");
        }

        string path = Path.Combine(Root, entry.Path.Replace('/', Path.DirectorySeparatorChar));
        string? fullPath = IsSafeIndexPath(entry.Path) ? FullPathUnderRoot(path, Root, entry.Path) : null;
        if (fullPath is not null
            && TreeLinkWalk.FirstLink(Root, entry.Path) is null)
        {
            byte[]? workingTree = await TryReadWorkingTreeBytesAsync(fullPath, ct).ConfigureAwait(false);
            if (workingTree is not null)
            {
                return workingTree;
            }

        }

        return await new GitCli(Root)
            .RunBytesAsync(["cat-file", "blob", entry.ObjectId], ct)
            .ConfigureAwait(false);
    }

    // The target text of every link of the list, read by one call for
    // all of them (#781): one `git cat-file --batch` process reads the
    // blob of every distinct object id the links hold — links that
    // share a blob share one read and one decoded text — where a read
    // per link would start one process per link. No blob above
    // MaxLinkTargetBytes is held in memory, and every kept blob is
    // decoded to its text the moment it is read, its bytes dropped
    // right after: the texts never sit next to the arrays they came
    // from. The bytes of the distinct blobs the call keeps are bounded
    // by MaxLinkTargetTotalBytes, counted while the answers are read:
    // past the bound the call stops with the LinkedPathsLimitException
    // of the SY-LINKS tool problem, so the bound caps the memory the
    // texts hold. The text of the link at i — its bytes as UTF-8, the
    // BOM dropped, the way ReadTextAsync reads a blob — or null there
    // when the repository holds no blob for the link or the blob is
    // above the bound; the caller resolves the text against the path
    // of its link. A link the repository holds no object for is an
    // object the index names and the repository lost: the call fails
    // with the GitCliException of a git failure.
    public async Task<IReadOnlyList<string?>> ReadLinkTargetsAsync(IReadOnlyList<IndexEntry> links, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(links);

        // The distinct object ids of the links, each with the place of
        // its answer: every id is read once, and the links that hold
        // the same blob share the answer of it.
        List<string> objectIds = [];
        int[] placeOfLink = new int[links.Count];
        Dictionary<string, int> placeOfId = [with(StringComparer.Ordinal)];
        for (int i = 0; i < links.Count; i++)
        {
            string objectId = links[i].ObjectId;
            if (!placeOfId.TryGetValue(objectId, out int place))
            {
                place = objectIds.Count;
                placeOfId[objectId] = place;
                objectIds.Add(objectId);
            }

            placeOfLink[i] = place;
        }

        // The decode of one kept blob, run inside the read (#781): the
        // bytes of the blob are counted at the moment they are kept —
        // past MaxLinkTargetTotalBytes the bound throws and the read
        // ends — and the text takes the place of the bytes, so the
        // call never holds the two of them together.
        long readBytes = 0;
        string DecodeKept(byte[] blob)
        {
            readBytes += blob.Length;
            if (readBytes > MaxLinkTargetTotalBytes)
            {
                throw new LinkedPathsLimitException(
                    "the directory links of the repository hold more than "
                    + MaxLinkTargetTotalBytes.ToString("N0", CultureInfo.InvariantCulture)
                    + " bytes of target texts; the gate does not truncate the listing (#781)");
            }

            return GitCli.DecodeUtf8(blob);
        }

        GitCli cli = new(Root);
        IReadOnlyList<string?> texts = await cli.ReadBlobsAsync(objectIds, MaxLinkTargetBytes, bytes => DecodeKept(bytes), ct).ConfigureAwait(false);

        string?[] targets = new string?[links.Count];
        for (int i = 0; i < links.Count; i++)
        {
            targets[i] = texts[placeOfLink[i]];
        }

        return targets;
    }

    // The target text of every symlink of the index, keyed by the path of
    // the link, read by the one batch of ReadLinkTargetsAsync and kept for
    // the run: the second caller asks the field, not git (#781, #901). A
    // link whose blob was above MaxLinkTargetBytes, or whose text is null
    // for any other reason, is no key of the answer: the readers take a
    // missing key as a link that names no place, the same answer the
    // single read gives them.
    public async Task<IReadOnlyDictionary<string, string>> ReadAllLinkTargetsAsync(CancellationToken ct)
    {
        if (_linkTexts is not null)
        {
            return _linkTexts;
        }

        List<IndexEntry> links = [];
        foreach (IndexEntry entry in Entries)
        {
            if (entry.IsSymlink)
            {
                links.Add(entry);
            }
        }

        Dictionary<string, string> texts = [with(StringComparer.Ordinal)];
        if (links.Count > 0)
        {
            IReadOnlyList<string?> read = await ReadLinkTargetsAsync(links, ct).ConfigureAwait(false);
            for (int i = 0; i < links.Count; i++)
            {
                if (read[i] is not null)
                {
                    texts[links[i].Path] = read[i]!;
                }
            }
        }

        _linkTexts = texts;

        return texts;
    }

    // The target text of one link — its bytes as UTF-8, the BOM
    // dropped — read by the same capped read as the batch of the
    // listing (#781): the header of the answer first, and the body of
    // a blob above MaxLinkTargetBytes dropped in chunks, never held,
    // and a kept blob decoded inside the read, so its bytes are never
    // held next to the text. Null when the blob of the link is above
    // that bound: a target longer than any path a system follows
    // names no place, and the link is dangling for the readers as it
    // is for the listing.
    public async Task<string?> ReadLinkTargetAsync(IndexEntry link, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(link);

        GitCli cli = new(Root);
        IReadOnlyList<string?> targets = await cli.ReadBlobsAsync([link.ObjectId], MaxLinkTargetBytes, bytes => GitCli.DecodeUtf8(bytes), ct).ConfigureAwait(false);

        return targets[0];
    }

    // True when the path of an index entry is one the gate may follow onto
    // the disk.
    //
    // These are the paths git itself refuses: the paths of the index are
    // relative, they hold no empty segment and no '.' or '..' segment
    // (verify_path). A hand-made .git/index can hold one all the same, and
    // a path that names no place must never be followed onto the disk: the
    // walk and the open must see the same path, or the gate reads a file
    // the index does not name. Such an entry is read from the blob the
    // index names.
    //
    // The names of the Win32 devices are refused as well (#827): a device
    // name is no path of a file, on any system, so an entry that ends in
    // one of them is read from the blob the index names.
    private static bool IsSafeIndexPath(string path)
    {
        if (path.Length is 0)
        {
            return false;
        }

        // Rooted, not absolute: the root is asked for (Path.GetPathRoot), not for a fully qualified path (#1118).
        if (!string.IsNullOrEmpty(Path.GetPathRoot(path)) || path.StartsWith('/', StringComparison.Ordinal))
        {
            // Rooted: the path leaves the root of the repository.
            return false;
        }

        if (path.Contains('\\', StringComparison.Ordinal) || path.Contains(':', StringComparison.Ordinal))
        {
            // A backslash is a separator of the system and a colon names a
            // drive or a stream: neither belongs to a path of the index.
            return false;
        }

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length is 0 || segment is "." or "..")
            {
                // An empty segment and a segment that names no place: git
                // refuses them, and the walk and the open would not see the
                // same path.
                return false;
            }
        }

        if (IsReservedDeviceName(RepositoryPaths.FileName(path)))
        {
            // A device name is no path of a file, on any system: the gate
            // reads the entry from the blob the index names.
            return false;
        }

        return true;
    }

    // True when the name of a file is a reserved device name of Win32
    // (#827): the name, with or without an extension, is `CON`, `PRN`,
    // `AUX`, `NUL`, `COM1`..`COM9` or `LPT1`..`LPT9`, or the name is
    // the console buffer `CONIN$` or `CONOUT$`. The names of the
    // devices are compared case-insensitively, and the trailing dots and
    // spaces a Win32 name drops are trimmed before the comparison: a
    // device name with a trailing dot or space is still a device name.
    private static bool IsReservedDeviceName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        string trimmed = name.TrimEnd('.', ' ');

        // The console buffers are compared as the whole name, and not as
        // the name before a dot.
        foreach (string console in _reservedConsoleNames)
        {
            if (string.Equals(trimmed, console, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        int dot = trimmed.LastIndexOf('.', StringComparison.Ordinal);
        string baseName = dot < 0 ? trimmed : trimmed[..dot];

        foreach (string device in _reservedDeviceNames)
        {
            if (string.Equals(baseName, device, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // The full path of the path, computed once: it makes the paths full
    // and hands the comparison to RepositoryPaths.CheckedFullPath. A
    // path the system refuses to name is not under the root.
    private static string? FullPathUnderRoot(string path, string root, string indexPath)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string fullRoot = Path.GetFullPath(root);
            return RepositoryPaths.CheckedFullPath(full, fullRoot, indexPath, Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    // True when the root git named truly holds the start directory (#1005):
    // the real path of the start directory, at or below the real path of
    // the root, on the file system of the run. Git's answer is physical
    // and the caller's spelling may be lexical, so the two are resolved
    // before they are compared. The comparison is the one the tree
    // boundary holds (PathBoundary), so the case counts only where the
    // file system ignores it, and the root may equal the start directory.
    // A side that resolves to no real path — the walk of the resolution
    // answers null (a link cycle, a read it cannot make), or the spelling
    // is empty — is not at or below the root: the answer fails closed in
    // the one expression below.
    //
    // The helper reads the file system and nothing else (internal for
    // InternalsVisibleTo), so the small rows drive it with the shapes the
    // run itself never hands it: git ran in the start directory and
    // printed the root, so both resolve, and the empty root LoadAsync
    // refuses before the guard runs. The one catch the code needs is the
    // ArgumentException, the refusal of a path with an embedded NUL: the
    // full-path calls keep such a spelling as written, and the attribute
    // probe of the walk, then the boundary's GetFullPath, refuse it. The
    // IOException and NotSupportedException arms of the round before are
    // deleted as pre-empted: every read of the resolution (the attribute
    // probe, the read of a link) is caught inside PathHelper.ResolveFinal,
    // and the GetFullPath of the boundary names no disk, so on Core
    // neither class can rise out of the compare.
    internal static bool RootHoldsStartDirectory(string startDirectory, string root)
    {
        try
        {
            return PathHelper.ResolveFinal(startDirectory) is { Length: > 0 } start
                && PathHelper.ResolveFinal(root) is { Length: > 0 } resolvedRoot
                && PathBoundary.IsAtOrUnder(start, resolvedRoot);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // The bytes of the file in the working tree, or null when the working
    // tree cannot give them: the file is not there, it is not a regular file,
    // or it cannot be read. Every one of these falls back to the blob the
    // index names: the gate judges the tracked content, and a file that
    // cannot be read must neither hang nor crash the run.
    //
    // The file attributes tell a directory and a link apart: a directory
    // carries `Directory`, a link carries `ReparsePoint`, and a device
    // carries `Device` where the runtime reports one. A regular file
    // carries none of them, so the mask of the three is empty.
    //
    // The size keeps a named pipe (a FIFO) out. The runtime reports a
    // pipe as a normal file (its attributes are `Normal`), and the .NET
    // API cannot tell a pipe apart from an empty file: the mode of a file
    // holds the permissions and not the type of the file. The read of a
    // pipe blocks until a writer opens it, so the run would hang on it,
    // and a pipe has no size. A file with no size is therefore never
    // opened: an empty file of the working tree is judged as the empty
    // file it is, and a pipe or a socket is judged as empty as well.
    //
    // What is not covered: a file that is replaced by a pipe between the
    // check and the read is still read, and the read of it blocks until a
    // writer opens it; a link that replaces a directory of the path
    // between the link walk and the open is not covered either, for the
    // checkout is taken to be unchanged during the run.
    private static async Task<byte[]?> TryReadWorkingTreeBytesAsync(string path, CancellationToken ct)
    {
        try
        {
            FileInfo info = new(path);
            if (!info.Exists)
            {
                // The index tracks the file, the working tree holds none.
                return null;
            }

            if ((int)(info.Attributes & NotARegularFile) is not 0)
            {
                // Not a regular file: a device (where the runtime reports
                // one), a directory or a link. The blob is read.
                return null;
            }

            if (info.Length is 0)
            {
                // A file with no size: an empty file, a pipe or a socket.
                // An empty file holds no bytes, and it is not opened.
                // A pipe or a socket is never opened either: the read of it
                // would block until a writer comes, so the run would hang.
                // Both are judged as empty.
                byte[] empty = [];
                return empty;
            }

            return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The gate judges the tracked content: a file that cannot be
            // read (a file without the permission, a file that is gone in
            // the meantime) must neither hang nor crash the run.
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            // The gate judges the tracked content: the same for a file the
            // run may not open.
            return null;
        }
    }

    // The entries of `git ls-files -s -z`: one record per entry, NUL
    // separated, of the form `<mode> <object> <stage>\t<path>`. The paths
    // are the ones git prints, with '/' between the segments, and the -z
    // makes git quote nothing: a path with a space or a non-ASCII character
    // is written as it is.
    //
    // A stage above 0 is an unmerged path: the index holds more than one
    // version of it, and the gate judges the repository, not a merge in
    // progress. Those entries are left out.
    private static List<IndexEntry> ParseEntries(string listing)
    {
        List<IndexEntry> entries = [];

        foreach (string record in listing.Split('\0'))
        {
            if (record.Length is 0)
            {
                continue;
            }

            // The path may hold a TAB itself, so the header ends at the
            // first one.
            int separator = record.IndexOf('\t', StringComparison.Ordinal);
            if (separator < 0)
            {
                throw new InvalidDataException("The index of the repository holds an entry git printed in no known form: " + record);
            }

            string[] fields = record[..separator].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length is not 3)
            {
                throw new InvalidDataException("The index of the repository holds an entry git printed in no known form: " + record);
            }

            if (fields[2] is not "0")
            {
                continue;
            }

            entries.Add(new IndexEntry(record[(separator + 1)..], fields[0], fields[1]));
        }

        return entries;
    }

    // Every directory the entries live in: the parents of every path, so
    // that the answer to "is this path a directory of the repository" is a
    // lookup and not a walk over the whole index.
    private void AddDirectories(string path)
    {
        string[] segments = path.Split('/');
        if (segments.Length < 2)
        {
            return;
        }

        StringBuilder directory = new();
        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (i > 0)
            {
                directory.Append('/');
            }

            directory.Append(segments[i]);
            _directories.Add(directory.ToString());
        }
    }
}
