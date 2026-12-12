using System.Security.Cryptography;
using Sy11a.Gate.FileTree;

namespace Sy11a.Lint.Report;

// #1417, the review's minor (TOCTOU): the hash of a file the gate verifies
// before the build loads it - the gate's own files (GateFilesCheck) and the
// closure's package files (PostRestoreClosureCheck) - read in ONE open. An
// lstat of the link count followed by a hash that opens the file by its path
// had a window between the two, and the open followed a link at the file's
// own name. Here an anchor directory is opened by its path (following
// links), every directory below it on the way to the file is opened relative
// to the one before it with O_DIRECTORY and O_NOFOLLOW (a link on the way is
// the link answer, never followed), the file is opened inside the last one
// with O_NOFOLLOW (a link, dangling or not, is ELOOP: the link answer), that
// descriptor is read with fstat - it must be a regular file with one name -
// and the bytes the hash reads come from that same descriptor. The
// descriptor reads are TreeFileRead's (UnixDescriptor, UnixStat), so the two
// cannot drift.
//
// What the anchor is, and what each caller relies on for the way to it
// (the review's m2):
// - PostRestoreClosureCheck (HashBelow) anchors at the packages root and
//   walks every directory below it with O_NOFOLLOW, so the link check by
//   path it makes first (IsLinkFree) has no window before the open: a link
//   swapped in on the way after it is refused here. The root itself is
//   followed, as IsLinkFree follows it (the root is the run's pinned bind).
// - GateFilesCheck's tool files (Hash) anchor at the tool's own directory,
//   the directory the running sy11a-lint was loaded from
//   (AppContext.BaseDirectory, and the targets' directory beside it outside
//   a 0001 run): the install's own place, which every sandbox binds
//   read-only.
// - GateFilesCheck's gate-made copies in the run directory (Hash) anchor at
//   the directory of the copy: the recorded copies, the policy copies (in
//   the run's policy root), and in a 0001 run the targets (TargetsPath) and
//   their inject-targets sibling, the per-run copies RunTargetsCopy makes in
//   <tempRoot>/tool. The gate made each before any repository code ran,
//   every sandbox binds them read-only, and the hash recorded at the write
//   decides.
//
// Host dependency (the review's m3): the read needs Linux's libc and a
// struct layout UnixStat declares. Off Linux the read is the hash by path
// (FileSha256 shape, PostRestoreClosureCheck.HashFileOrNull): it follows a
// link at the name and cannot read the link count (Names: 1), so the link
// and the second-name refusals are OFF there; no restore or build sandbox
// runs on those hosts, so no sandboxed code can plant either. On Linux with
// an architecture UnixStat does not declare, the read is the missing answer
// (fail closed), never a hash by path; so is a libc that lacks the exports,
// and any other failure of the interop the read may refuse.
internal static class SingleNameFile
{
    private const int ChunkBytes = 81920;

    private const string Check = "the single-name read of a gate-verified file";

    private static readonly SingleNameFileHash _missing = new(SingleNameFileKind.Missing, Sha256: null, Names: 0);

    private static readonly SingleNameFileHash _link = new(SingleNameFileKind.Link, Sha256: null, Names: 0);

    // The file anchored at its own directory.
    internal static SingleNameFileHash Hash(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return Read(path, root: null);
    }

    // The file anchored at `root`, every directory between the two opened
    // without following a link; a path not spelled strictly below the root
    // is the missing answer.
    internal static SingleNameFileHash HashBelow(string path, string root)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(root);

        return Read(path, root);
    }

    private static SingleNameFileHash Read(string path, string? root)
    {
        if (!OperatingSystem.IsLinux())
        {
            return HashByPath(path);
        }

        if (UnixStat.HostLimitation(Check) is not null)
        {
            return _missing;
        }

        try
        {
            string full = Path.GetFullPath(path);
            string? anchor = root is null ? Path.GetDirectoryName(full) : Path.GetFullPath(root);
            return anchor is { Length: > 0 } && PathBoundary.IsUnderPath(full, anchor) ? HashOnHost(full, anchor) : _missing;
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            return _missing;
        }
    }

    // Off Linux only (the class comment): the hash by path, and the name's
    // absence - no file, no directory, no link at it - as NotFound.
    private static SingleNameFileHash HashByPath(string path)
    {
        if (PostRestoreClosureCheck.HashFileOrNull(path) is { } byPath)
        {
            return new SingleNameFileHash(SingleNameFileKind.Hashed, byPath, Names: 1);
        }

        try
        {
            return !File.Exists(path) && !Directory.Exists(path) && new FileInfo(path).LinkTarget is null
                ? new SingleNameFileHash(SingleNameFileKind.NotFound, Sha256: null, Names: 0)
                : _missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return _missing;
        }
    }

    private static SingleNameFileHash HashOnHost(string full, string anchor)
    {
        string[] segments = Path.GetRelativePath(anchor, full).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length is 0 || Array.Exists(segments, static segment => segment is "." or ".."))
        {
            return _missing;
        }

        UnixDescriptor directory = UnixDescriptor.OpenAnchor(anchor, out _);
        try
        {
            if (directory.IsInvalid)
            {
                return _missing;
            }

            for (int i = 0; i < segments.Length - 1; i++)
            {
                UnixDescriptor next = UnixDescriptor.OpenDirectoryAt(directory, segments[i], out int errno);
                if (next.IsInvalid)
                {
                    next.Dispose();
                    return WayFailure(directory, segments[i], errno);
                }

                directory.Dispose();
                directory = next;
            }

            return HashName(directory, segments[^1]);
        }
        finally
        {
            directory.Dispose();
        }
    }

    // A directory of the way the kernel would not open with O_NOFOLLOW:
    // Linux answers ENOTDIR both for a link and for a file standing there,
    // so the name is read once more without following it - a link is the
    // link answer, anything else the missing one.
    private static SingleNameFileHash WayFailure(UnixDescriptor directory, string name, int errno)
    {
        return errno is UnixDescriptor.NotDirectory or UnixDescriptor.TooManyLinks
            && UnixStat.TryStatAt(directory, name, out _) is { } facts
            && UnixStat.IsSymbolicLink(facts.Mode)
            ? _link
            : _missing;
    }

    // The file's own open: ELOOP is a link at the name (dangling or not),
    // ENOENT the name's absence, every other failure the missing answer.
    private static SingleNameFileHash HashName(UnixDescriptor directory, string name)
    {
        using UnixDescriptor file = UnixDescriptor.OpenFileAt(directory, name, out int errno);
        if (file.IsInvalid)
        {
            return errno switch
            {
                UnixDescriptor.TooManyLinks => _link,
                UnixDescriptor.NoEntry => new SingleNameFileHash(SingleNameFileKind.NotFound, Sha256: null, Names: 0),
                _ => _missing,
            };
        }

        return HashDescriptor(file);
    }

    // The shared lock is the one the BCL's FileShare.Read open took (as in
    // TreeFileRead): a writer holding the file exclusively is the missing
    // answer, as the IOException of that open was.
    private static SingleNameFileHash HashDescriptor(UnixDescriptor file)
    {
        if (file.TryLockShared() is UnixDescriptor.WouldBlock
            || UnixStat.TryStatDescriptor(file, out _) is not { } held
            || !UnixStat.IsRegular(held.Mode))
        {
            return _missing;
        }

        if (held.Nlink > 1)
        {
            return new SingleNameFileHash(SingleNameFileKind.SecondName, Sha256: null, held.Nlink);
        }

        using IncrementalHash sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[ChunkBytes];
        long offset = 0;
        while (true)
        {
            int read = file.ReadAt(buffer, 0, buffer.Length, offset, out _);
            if (read < 0)
            {
                return _missing;
            }

            if (read is 0)
            {
                break;
            }

            sha256.AppendData(buffer, 0, read);
            offset += read;
        }

        return new SingleNameFileHash(SingleNameFileKind.Hashed, Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant(), Names: 1);
    }
}
