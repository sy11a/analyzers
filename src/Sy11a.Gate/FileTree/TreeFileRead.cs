using System.Runtime.InteropServices;

namespace Sy11a.Gate.FileTree;

// The link-safe read of one file of an untrusted tree (#884, #1041, #1044):
// the one read every gate makes of a file a foreign process could have
// planted — the TRX, Cobertura and mutation reports a sandboxed run leaves
// in its writable bind (sy11a-test's RunResultFile), and the .gitignore of
// the lint directory the affected run reads back before it rewrites it
// (Lint's SelectionRunDirectory). The callers word their own refusals;
// the way the bytes are reached is this one, so it cannot drift between
// them.
//
// The way, in the order it runs:
//
// 1. The anchor — the root the caller names; the file must be spelled
//    below it — is opened by its path, following links: the part of the
//    way at and above the root is the caller's choice (TreeLinkWalk's
//    rule).
// 2. Every directory below the anchor is opened relative to the one
//    before it (openat) with O_DIRECTORY and O_NOFOLLOW: a link on the
//    way is refused by the kernel, at the moment of the open, and never
//    followed. A path check followed by an open by path had a window in
//    between (#703); a chain of descriptors has none — the directory a
//    name was checked in is the directory the next name is opened in.
// 3. The file's name is read inside its directory without following it
//    (fstatat, AT_SYMLINK_NOFOLLOW): a link, a FIFO, a socket, a device or
//    a directory is refused by its kind BEFORE anything is opened, so the
//    planted file a run leaves behind is never opened at all; a file with
//    a second name (a hard link, #601) and a file past the caller's bound
//    are refused there too.
// 4. The file is opened relative to its directory with O_NOFOLLOW,
//    O_NONBLOCK and O_NOCTTY: a link swapped in after step 3 is ELOOP, a
//    FIFO swapped in never blocks the open (#1041 item 2: the window
//    between the type check and the open is closed by the kernel, not
//    narrowed).
// 5. The open descriptor is read (fstat) and compared with step 3: the
//    same device and inode, still a regular file with one name, still
//    within the bound. Anything else was swapped in between the two
//    steps, and the read refuses it as changed.
// 6. The bytes are read from the descriptor, at most the size step 5
//    answered: a file that grows after the fstat cannot push more than
//    the bound into the caller.
//
// The failures (#1041 item 3): ENOENT and ENOTDIR are the one "gone"
// answer — the file, or a directory on its way, is not there (ENOTDIR is
// a file standing where a directory of the way should be); a link on the
// way is the link answer; every other errno (EACCES, ELOOP past step 3,
// EIO, ...) is a refusal with the kernel's own wording. The host
// limitations — another operating system, an undeclared architecture, a
// libc without the exports — refuse, fail closed: a file the read cannot
// open this way is a file it must not open some other way.
//
// A path not spelled strictly below the root (an alias of the root, a file
// outside the tree, the root itself) is refused before anything is opened
// (#1220, the PR #1202 review's minor 5): anchoring it at its own directory
// would open that directory by its path, following links, and hold only the
// file itself to O_NOFOLLOW. Every caller names a file below its root.
public static class TreeFileRead
{
    // The name of this read in a limitation's wording.
    private const string Check = "the link-safe read of the tree";

    // The test seam of the window between step 3 and step 4 (#1041 item
    // 2): a row swaps the checked file for a FIFO, a link or another file
    // right there, so the answer of the swap is pinned and not only
    // argued. Flow-local (AsyncLocal), so a row's swap reaches its own
    // read only; null — nothing runs — everywhere else, production
    // included.
    private static readonly AsyncLocal<Action<string>?> _betweenCheckAndOpen = new();

    internal static Action<string>? BetweenCheckAndOpen
    {
        get => _betweenCheckAndOpen.Value;
        set => _betweenCheckAndOpen.Value = value;
    }

    // The bytes of the regular file at `path`, or why they were not read.
    // `cap` bounds the bytes a read may return: a file past it is refused
    // before it is opened.
    public static TreeFileReadResult ReadRegular(string path, string untrustedRoot, long cap)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(untrustedRoot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cap);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cap, Array.MaxLength);

        if (UnixStat.HostLimitation(Check) is { } limitation)
        {
            return TreeFileReadResult.Unsupported(limitation);
        }

        try
        {
            return ReadOnHost(Path.GetFullPath(path), Path.GetFullPath(untrustedRoot), cap);
        }
        catch (DllNotFoundException)
        {
            return TreeFileReadResult.Unsupported(UnixStat.MissingExportLimitation(Check));
        }
        catch (EntryPointNotFoundException)
        {
            return TreeFileReadResult.Unsupported(UnixStat.MissingExportLimitation(Check));
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            // Any other failure of the interop is a refusal too, named by
            // its type: the read did not happen, and the caller must not
            // read the file some other way. The fatal kinds propagate.
            return TreeFileReadResult.Unsupported(UnixStat.InteropFailureLimitation(Check, ex));
        }
    }

    // Steps 1 and 2: the anchor, then one directory descriptor per
    // segment, each opened in the one before it.
    private static TreeFileReadResult ReadOnHost(string full, string root, long cap)
    {
        if (!PathBoundary.IsUnderPath(full, root))
        {
            return TreeFileReadResult.OutsideRoot(root);
        }

        string anchor = root;
        string[] segments = Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        UnixDescriptor directory = UnixDescriptor.OpenAnchor(anchor, out int errno);
        try
        {
            if (directory.IsInvalid)
            {
                return OpenFailure(errno, full);
            }

            string walked = anchor;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                walked = Path.Combine(walked, segments[i]);
                UnixDescriptor next = UnixDescriptor.OpenDirectoryAt(directory, segments[i], out errno);
                if (next.IsInvalid)
                {
                    next.Dispose();
                    return DirectoryFailure(directory, segments[i], walked, errno);
                }

                directory.Dispose();
                directory = next;
            }

            return ReadName(directory, segments[^1], full, cap);
        }
        finally
        {
            directory.Dispose();
        }
    }

    // A directory of the way the kernel would not open with O_NOFOLLOW.
    // Linux answers ENOTDIR both for a link and for a file standing where
    // the directory should be, so the name is read once more without
    // following it: a link is the link answer, a directory there now was
    // swapped in between the two calls (changed), and anything else —
    // a file in the way, a name that is gone — is the gone answer.
    private static TreeFileReadResult DirectoryFailure(UnixDescriptor directory, string name, string walked, int errno)
    {
        if (errno is not (UnixDescriptor.NotDirectory or UnixDescriptor.TooManyLinks))
        {
            return OpenFailure(errno, walked);
        }

        // The second look's own failure by its errno too (#1041 item 3):
        // only ENOENT and ENOTDIR are gone.
        UnixStat.PathFacts? facts = UnixStat.TryStatAt(directory, name, out int statErrno);
        if (facts is not { } found)
        {
            return OpenFailure(statErrno, walked);
        }

        if (UnixStat.IsSymbolicLink(found.Mode))
        {
            return TreeFileReadResult.Link(walked);
        }

        return UnixStat.IsDirectory(found.Mode) ? TreeFileReadResult.Changed() : TreeFileReadResult.Gone();
    }

    // Steps 3 to 6: the name without following it, the open, the
    // comparison, the bounded read.
    private static TreeFileReadResult ReadName(UnixDescriptor directory, string name, string full, long cap)
    {
        UnixStat.PathFacts? named = UnixStat.TryStatAt(directory, name, out int errno);
        if (named is not { } facts)
        {
            return OpenFailure(errno, full);
        }

        if (Refusal(facts, full, cap) is { } refused)
        {
            return refused;
        }

        BetweenCheckAndOpen?.Invoke(full);
        using UnixDescriptor file = UnixDescriptor.OpenFileAt(directory, name, out errno);
        if (file.IsInvalid)
        {
            return errno is UnixDescriptor.TooManyLinks ? TreeFileReadResult.Link(full) : OpenFailure(errno, full);
        }

        // The writer's exclusive lock is honoured the way the BCL's
        // FileShare.Read open honoured it (UnixDescriptor's comment); a
        // file system that keeps no locks is no refusal, as with the BCL.
        if (file.TryLockShared() is UnixDescriptor.WouldBlock)
        {
            return TreeFileReadResult.Unreadable("another process holds it locked");
        }

        UnixStat.PathFacts? opened = UnixStat.TryStatDescriptor(file, out errno);
        if (opened is not { } held)
        {
            return OpenFailure(errno, full);
        }

        if (held.Device != facts.Device || held.Inode != facts.Inode || !UnixStat.IsRegular(held.Mode) || held.Nlink > 1)
        {
            return TreeFileReadResult.Changed();
        }

        return held.Size > cap ? TreeFileReadResult.TooLarge() : ReadBytes(file, (int)held.Size);
    }

    // The refusals the name's own facts decide, before anything is opened.
    private static TreeFileReadResult? Refusal(UnixStat.PathFacts facts, string full, long cap)
    {
        if (UnixStat.IsSymbolicLink(facts.Mode))
        {
            return TreeFileReadResult.Link(full);
        }

        if (!UnixStat.IsRegular(facts.Mode))
        {
            return TreeFileReadResult.NotRegular(UnixStat.KindWord(facts.Mode));
        }

        if (facts.Nlink > 1)
        {
            return TreeFileReadResult.SecondName();
        }

        return facts.Size > cap ? TreeFileReadResult.TooLarge() : null;
    }

    // Step 6: at most `size` bytes from the descriptor; a file that shrank
    // since the fstat answers the bytes that are there.
    private static TreeFileReadResult ReadBytes(UnixDescriptor file, int size)
    {
        byte[] buffer = new byte[size];
        int read = 0;
        while (read < size)
        {
            int chunk = file.ReadAt(buffer, read, size - read, read, out int errno);
            if (chunk < 0)
            {
                return TreeFileReadResult.Unreadable(Marshal.GetPInvokeErrorMessage(errno));
            }

            if (chunk is 0)
            {
                break;
            }

            read += chunk;
        }

        return TreeFileReadResult.Read(buffer.AsMemory(0, read));
    }

    // A failed open or read by its errno: ENOENT and ENOTDIR are gone,
    // ELOOP is a link at the name, every other errno is a refusal with
    // the kernel's own wording.
    private static TreeFileReadResult OpenFailure(int errno, string name)
    {
        return errno switch
        {
            UnixDescriptor.NoEntry or UnixDescriptor.NotDirectory => TreeFileReadResult.Gone(),
            UnixDescriptor.TooManyLinks => TreeFileReadResult.Link(name),
            _ => TreeFileReadResult.Unreadable(Marshal.GetPInvokeErrorMessage(errno)),
        };
    }
}
