using System.Runtime.InteropServices;
using System.Text;

namespace Sy11a.Gate.FileTree;

// The fd-relative delete of a tree (#1246, N13 slice EG, item 11): the
// vacuity base tree's own cleanup and the sweep of the leftovers of a
// killed run remove a tree that stands under the shared, sticky /tmp -
// a place another user can write in.
//
// The managed walk (Directory.Delete(recursive: true) and the sweep's own
// recursion) names every entry by path: the name is read by one call and
// removed by another, and a name that is swapped in between is removed as
// it stands. The walk below closes that window with directory
// descriptors:
//
// 1. The parent of the tree is opened by its path - the links on the way
//    to it are the caller's own choice (TreeLinkWalk's rule) - and the
//    tree's name is read in it without following a link at it (fstatat
//    with AT_SYMLINK_NOFOLLOW): the owner and the kind are the entry's
//    own, and a link is read as a link.
// 2. An entry that is not a directory is removed by name in the directory
//    that holds it (unlinkat): a file, a link, a FIFO or a socket - the
//    link itself, never what it names.
// 3. A directory of the tree is opened in the directory that holds it
//    (openat with O_DIRECTORY and O_NOFOLLOW) and walked the same way:
//    the descriptor is the directory the name was checked in, and a link
//    swapped in for it is refused by the kernel, never entered. The
//    opened directory is checked again (its device, inode and owner are
//    the ones the name had): a link, a file or another directory swapped
//    in after the name was read is neither entered nor removed, and the
//    refusal names it.
// 4. The directory that was walked is removed by name in the directory
//    that holds it (unlinkat with AT_REMOVEDIR), after it was emptied.
// 5. An entry that is not owned by the caller is left where it is: the
//    directory that holds it stays too (its removal fails with
//    ENOTEMPTY), and the refusal names it.
//
// The names come from the kernel's own getdents64, so the entries are
// read in the directory the descriptor holds - never by a path that a
// foreign process could rename underneath. A name is kept as the raw
// bytes the kernel wrote and handed back as those bytes (#1246 m6): a
// name that is not UTF-8 is removed like any other. A refusal names an
// entry in its shown form only (UntrustedText, #1246 m2): the names are
// the tree's own, and no control character, escape or newline of one
// reaches a problem line. The shown path is capped as a whole (TextCap),
// so a deep tree of long names cannot make an unbounded line either.
//
// The walk is capped in depth (MaxDepth): a tree that is nested deeper
// than the cap is not descended into - the directory stays where it is
// and the refusal names it - so a planted chain of thousands of nested
// directories cannot overflow the stack of the thread that walks the
// tree (an uncatchable crash, and one every sweep would meet again).
//
// The walk stays on the device of the tree's root (#1246, the same-device
// guard): an entry on another device - a mount point inside the tree, a
// bind-mounted file - is neither entered nor removed, and the refusal
// names it, so a file system mounted into the tree never loses its
// contents to the delete. A bind mount of a directory of the SAME file
// system shares the device and is not told apart by it (residual: only
// statx's STATX_ATTR_MOUNT_ROOT or openat2's RESOLVE_NO_XDEV tell it,
// and neither is in the declared layout); mounting one takes the
// privilege of the mount namespace the tree is in.
//
// A directory that was walked and is not at its name any more when it is
// removed (ENOENT from the unlinkat) is gone only when the kernel says the
// directory itself is dead (getdents64 on its descriptor answers ENOENT,
// the VFS's own IS_DEADDIR check): another delete of the same tree
// removed it. A directory that still lives was moved out of the tree (or
// to another name) during the walk; it is a refusal that names it, never
// read as gone (#1246).
//
// The failures: a name that is gone (ENOENT) is a success - the tree is
// gone all the same - and every other errno is a refusal that names it.
// The host limitations (another operating system, an architecture without
// a declared layout) keep the managed walk: the fd-relative delete is a
// Linux path, and a host that cannot take it deletes the tree the way it
// always did.
//
// The residuals (#1246), stated where the walk cannot close them:
// - The owner check and the removal of a non-directory are two calls
//   (fstatat, then unlinkat by name): Linux has no unlinkat that removes
//   a name only when it still names the inode that was checked. In a
//   directory of the tree that another user may write in, that user can
//   swap the name in between, and their own entry is unlinked - only an
//   entry they put there themselves, in a directory of the caller's they
//   could write in (fs.protected_hardlinks keeps them from linking a
//   third party's file in). A directory swapped in before the open is
//   never entered (the recheck of its descriptor).
// - The removal of a walked directory is by name too (unlinkat with
//   AT_REMOVEDIR, after the walk emptied it): an EMPTY directory that the
//   same user swaps in at the name in that window is removed in its place,
//   and the walked one, moved away, goes unreported - again only an entry
//   they put there themselves, and one that holds nothing.
// - The same-device guard tells a mount by the device the kernel reports,
//   so an entry of a btrfs subvolume or an overlayfs entry that reports
//   another device than the root's is refused too: fail-closed, a false
//   refusal that leaves the entry in place, never a removal past a mount.
// - The managed walk of a host that cannot take this delete (another
//   operating system, an undeclared architecture) checks a path and then
//   removes it by that path (check-then-act): the BCL has no fd-relative
//   removal there. The sweep reads no owner on such a host (its stat
//   read is the same libc's), so it sweeps nothing there; only a run's
//   own cleanup of the tree it made (BaseTree) takes the managed
//   Directory.Delete, which removes a link and never follows it.
public static partial class SafeTreeDelete
{
    // The name of this delete in a limitation's wording.
    private const string Check = "the fd-relative tree delete";

    // The flag of unlinkat for a file or a link: none.
    private const int RemoveFile = 0;

    // AT_REMOVEDIR: the flag of unlinkat that removes a directory (the
    // empty one) instead of a file.
    private const int RemoveDirectory = 0x200;

    // The kernel's getdents64: 217 on x86-64 (the kernel's own
    // syscall_64.tbl) and 61 in the asm-generic table arm64 keeps.
    private const long SysGetdents64X64 = 217;

    private const long SysGetdents64Arm64 = 61;

    // The buffer of one getdents64 call: the kernel's entries hold a
    // name of at most 255 bytes and the record that carries it, so the
    // buffer holds many of them at once.
    private const int BufferSize = 4096;

    // The depth of the walk: the tree's own root is 0, the entries of
    // the root are 1, and so on. The cap is what keeps a planted chain
    // of nested directories from ending the thread's stack - the walk
    // is a recursion - and the walk does not descend past it: the
    // directory is left in place and the refusal names it.
    private const int MaxDepth = 256;

    // The layout of the kernel's linux_dirent64 record: d_ino (8 bytes),
    // d_off (8), d_reclen (2), d_type (1), and the name after them. The
    // record is in the kernel's own byte order, which is the order of the
    // two declared architectures.
    private const int RecordLengthOffset = 16;

    private const int NameOffset = 19;

    // Whether the delete can run on this host: the fd-relative walk
    // needs Linux's libc and one of the two architectures the stat read
    // declares. A host that cannot take it keeps the managed walk.
    public static bool IsSupported => UnixStat.HostLimitation(Check) is null;

    // Removes the tree at `path`: the directory itself and everything
    // under it, following no link, and removing only what the owner
    // `uid` owns. Null when the tree is gone - removed, or gone before -
    // or when it is not the caller's to remove (it stays where it is);
    // the refusal otherwise, the depth refusal of the walk included.
    public static string? Delete(string path, uint uid) => Delete(path, uid, classified: null, removing: null);

    // The same delete with the test seam of the race defences (#1246 m5):
    // `classified` is called with the path of every directory of the tree
    // after its name was read and classified (fstatat) and before it is
    // opened (openat), the window a swap of the name would use. The public
    // delete passes none, so the walk calls nothing there; the seam is a
    // parameter and never a static, so no two walks share it.
    internal static string? Delete(string path, uint uid, Action<string>? classified)
        => Delete(path, uid, classified, removing: null);

    // The same delete with both windows of the race seam (#1246): besides
    // `classified`, `removing` is called with the path of every entry the
    // walk is about to remove by name (unlinkat) - a file or a link after
    // its name was classified, a directory after it was opened, checked
    // and emptied - the open-to-unlink window a swap or a move of the
    // name would use.
    internal static string? Delete(string path, uint uid, Action<string>? classified, Action<string>? removing)
        => Delete(path, uid, classified, removing, device: null);

    // The same delete with the seam of the same-device guard (#1246):
    // `device` is called with the path and the real device of every entry
    // the walk reads, the root's included, and answers the device the guard
    // compares - so a test without the privilege to mount can stand an
    // entry on another device. The public delete passes none, and the guard
    // compares the device the kernel reported.
    internal static string? Delete(string path, uint uid, Action<string>? classified, Action<string>? removing, Func<string, ulong, ulong>? device)
    {
        ArgumentNullException.ThrowIfNull(path);

        string? limitation = UnixStat.HostLimitation(Check);
        if (limitation is not null)
        {
            return limitation;
        }

        // The tree is an entry of its parent: the parent is opened and the
        // name is read and removed in it, exactly as any other entry of
        // the tree is.
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string name = Path.GetFileName(full);
        string? parent = Path.GetDirectoryName(full);
        if (name.Length is 0 || parent is null)
        {
            return $"the tree {UntrustedText.Show(path)} names no entry of a directory and cannot be removed entry by entry";
        }

        using UnixDescriptor directory = UnixDescriptor.OpenAnchor(parent, out int errno);
        if (directory.IsInvalid)
        {
            // The parent is gone: the tree is gone with it.
            return errno is UnixDescriptor.NoEntry ? null : Refusal(UntrustedText.Show(parent), errno);
        }

        Walk walk = new(uid, Device: 0, classified, removing, device);
        return DeleteEntry(walk, directory, UnixDescriptor.Terminated(name), Place.Root(full), depth: 0);
    }

    // One entry of a directory: the entry is read in the directory that
    // holds it, by the raw bytes of its name (NUL-terminated), and a
    // directory is walked in the descriptor that holds it. `depth` is the
    // entry's own depth in the tree (the root is 0).
    private static string? DeleteEntry(Walk walk, UnixDescriptor directory, byte[] name, Place place, int depth)
    {
        UnixStat.PathFacts? facts = UnixStat.TryStatAt(directory, name, out int errno);
        if (facts is not { } found)
        {
            // The name is gone: there is nothing left to remove.
            return errno is UnixDescriptor.NoEntry ? null : Refusal(place.Shown, errno);
        }

        if (found.Uid != walk.Uid)
        {
            // The entry is not the caller's: it stays where it is.
            return null;
        }

        // The device of the walk is the root's own; an entry below the root
        // on another device is a mount point inside the tree: it is neither
        // entered nor removed, and the refusal names it.
        ulong entryDevice = walk.DeviceSeen?.Invoke(place.Path, found.Device) ?? found.Device;
        Walk here = depth is 0 ? walk with { Device = entryDevice } : walk;
        if (entryDevice != here.Device)
        {
            return $"{place.Shown}: another file system is mounted at the name (another device than the tree's); it is left in place";
        }

        if (!UnixStat.IsDirectory(found.Mode))
        {
            here.Removing?.Invoke(place.Path);
            return Unlink(directory, name, place.Shown, RemoveFile);
        }

        if (depth >= MaxDepth)
        {
            // The tree is nested deeper than the cap: it is not descended into,
            // it stays where it is, and the refusal names it.
            return $"{place.Shown}: the tree is nested deeper than {MaxDepth} directories, left in place";
        }

        here.Classified?.Invoke(place.Path);
        return DeleteDirectory(here, directory, name, place, found, depth);
    }

    // A directory of the tree, classified by its name: it is opened in the
    // directory that holds it (O_DIRECTORY, O_NOFOLLOW), the opened
    // directory is checked to be the one that was classified, it is
    // emptied, and it is removed by its name.
    private static string? DeleteDirectory(Walk walk, UnixDescriptor directory, byte[] name, Place place, UnixStat.PathFacts found, int depth)
    {
        using UnixDescriptor child = UnixDescriptor.OpenDirectoryAt(directory, name, out int errno);
        if (child.IsInvalid)
        {
            return OpenRefusal(place.Shown, errno);
        }

        string? refusal = Recheck(child, found, walk.Uid, place.Shown) ?? DeleteContents(walk, child, place, depth);
        if (refusal is not null)
        {
            return refusal;
        }

        walk.Removing?.Invoke(place.Path);
        return RemoveWalkedDirectory(directory, name, child, place.Shown);
    }

    // The removal of a directory that was walked, by its name in the
    // directory that held it. A name that is gone is a success only when
    // the directory itself is dead - removed by another delete of the same
    // tree; a directory that still lives at another place was moved during
    // the walk, and the refusal names it (#1246).
    private static string? RemoveWalkedDirectory(UnixDescriptor directory, byte[] name, UnixDescriptor child, string shown)
    {
        UnixDescriptor.RequireTerminated(name);
        if (UnsafeNativeMethods.UnlinkAt(directory, name, RemoveDirectory) is 0)
        {
            return null;
        }

        int errno = Marshal.GetLastPInvokeError();
        if (errno is not UnixDescriptor.NoEntry)
        {
            return Refusal(shown, errno);
        }

        return IsDead(child)
            ? null
            : $"{shown}: the directory was moved away from its name during the walk; it is left where it stands now";
    }

    // Whether an open directory was removed: the kernel answers getdents64
    // on the descriptor of a removed directory with ENOENT (the VFS's
    // IS_DEADDIR check, made on every call, at any position), and a live
    // directory with its entries or the end of them.
    private static bool IsDead(UnixDescriptor child)
    {
        byte[] buffer = new byte[BufferSize];
        long written = UnsafeNativeMethods.Getdents64(Number(), child, buffer.AsSpan(), (nuint)buffer.Length);
        return written < 0 && Marshal.GetLastPInvokeError() is UnixDescriptor.NoEntry;
    }

    // The open of a classified directory failed: a name that is gone is a
    // success, and a link or a file that stands at the name now (ENOTDIR,
    // or ELOOP) was swapped in after the name was read - it is neither
    // entered nor removed, and the refusal names it.
    private static string? OpenRefusal(string shown, int errno)
    {
        return errno switch
        {
            UnixDescriptor.NoEntry => null,
            UnixDescriptor.NotDirectory or UnixDescriptor.TooManyLinks => Swapped(shown, "a link or a file"),
            _ => Refusal(shown, errno),
        };
    }

    // The opened directory is the one that was checked: its own facts
    // decide, not the name's. Another directory at the name (another
    // device or inode, or another owner) was swapped in after the name
    // was read: it is neither walked nor removed, and the refusal names it.
    private static string? Recheck(UnixDescriptor child, UnixStat.PathFacts found, uint uid, string shown)
    {
        UnixStat.PathFacts? opened = UnixStat.TryStatDescriptor(child, out int statErrno);
        if (opened is not { } held)
        {
            return Refusal(shown, statErrno);
        }

        bool same = held.Uid == uid && held.Device == found.Device && held.Inode == found.Inode;
        return same ? null : Swapped(shown, "another directory");
    }

    // The refusal of an entry that changed between its read and its open.
    private static string Swapped(string shown, string what)
        => $"{shown}: {what} stands at the name now, swapped in after the name was read; it is left in place";

    // The entries of one directory, removed one by one: the names are
    // read from the kernel's own getdents64, in the directory the
    // descriptor holds. `depth` is the depth of the directory itself,
    // so its entries are one level deeper.
    private static string? DeleteContents(Walk walk, UnixDescriptor directory, Place place, int depth)
    {
        (List<byte[]> names, string? refusal) = ReadNames(directory, place.Shown);
        if (refusal is not null)
        {
            return refusal;
        }

        foreach (byte[] name in names)
        {
            string? entryRefusal = DeleteEntry(walk, directory, name, place.Child(name), depth + 1);
            if (entryRefusal is not null)
            {
                return entryRefusal;
            }
        }

        return null;
    }

    // The removal of a name in an open directory, by the raw bytes of the
    // name: a file or a link with no flag, a directory with AT_REMOVEDIR.
    // A name that is gone is a success.
    private static string? Unlink(UnixDescriptor directory, byte[] name, string shown, int flags)
    {
        UnixDescriptor.RequireTerminated(name);
        if (UnsafeNativeMethods.UnlinkAt(directory, name, flags) is 0)
        {
            return null;
        }

        int errno = Marshal.GetLastPInvokeError();
        return errno is UnixDescriptor.NoEntry ? null : Refusal(shown, errno);
    }

    // The names of the entries of one directory, read from the kernel's
    // own getdents64: the entries are read in the directory the
    // descriptor holds, so a name that is renamed in the meantime is
    // still the name the directory had.
    private static (List<byte[]> Names, string? Refusal) ReadNames(UnixDescriptor directory, string shown)
    {
        List<byte[]> names = [];
        byte[] buffer = new byte[BufferSize];
        while (true)
        {
            long written = UnsafeNativeMethods.Getdents64(Number(), directory, buffer.AsSpan(), (nuint)buffer.Length);
            if (written < 0)
            {
                // A directory that was removed while it was open reads as
                // ENOENT (another delete of the same tree - a second sweep
                // - emptied and removed it): it is gone, and so are its
                // entries.
                int errno = Marshal.GetLastPInvokeError();
                return (names, errno is UnixDescriptor.NoEntry ? null : Refusal(shown, errno));
            }

            if (written is 0)
            {
                return (names, null);
            }

            if (!AddNames(names, buffer, (int)written))
            {
                return (names, $"could not remove {shown}: the kernel's directory record is malformed");
            }
        }
    }

    // The names of the records the kernel wrote: every record holds the
    // length of the record and the name, NUL-terminated, after its
    // header. False when a record is malformed.
    private static bool AddNames(List<byte[]> names, byte[] buffer, int written)
    {
        int offset = 0;
        while (offset < written)
        {
            int length = BitConverter.ToUInt16(buffer.AsSpan(offset + RecordLengthOffset));
            if (length < NameOffset + 1 || offset + length > written)
            {
                return false;
            }

            byte[] name = Name(buffer, offset, length);
            if (!IsDotEntry(name))
            {
                names.Add(name);
            }

            offset += length;
        }

        return true;
    }

    // The name of one record: the bytes of the name after the header of
    // the record, up to its NUL, and the NUL itself - the raw bytes the
    // kernel wrote, whatever their encoding (#1246 m6): the name is handed
    // back to the kernel as those bytes, and decoded only to be shown.
    private static byte[] Name(byte[] buffer, int offset, int length)
    {
        ReadOnlySpan<byte> record = buffer.AsSpan(offset + NameOffset, length - NameOffset);
        int end = record.IndexOf((byte)0);
        ReadOnlySpan<byte> raw = end < 0 ? record : record[..end];
        byte[] name = new byte[raw.Length + 1];
        raw.CopyTo(name);
        return name;
    }

    // The entries "." and "..", NUL-terminated: the directory itself and
    // its parent, never removed.
    private static bool IsDotEntry(byte[] name)
        => name.AsSpan().SequenceEqual(".\0"u8) || name.AsSpan().SequenceEqual("..\0"u8);

    // The refusal of a removal that failed: the kernel's own wording for
    // the errno, and the entry in its shown form.
    private static string Refusal(string shown, int errno)
        => $"could not remove {shown}: {Marshal.GetPInvokeErrorMessage(errno)}";

    // The facts of one walk: the owner every entry is checked against, the
    // device of the tree's root every entry below it must be on (set when
    // the root is read), the two windows of the test seam and the device
    // seam of the same-device guard (Delete's own comments), null outside
    // the tests.
    private sealed record Walk(uint Uid, ulong Device, Action<string>? Classified, Action<string>? Removing, Func<string, ulong, ulong>? DeviceSeen);

    // The place of one entry: its path (decoded for the test seam only; a
    // byte that is not UTF-8 is a replacement there) and its shown form,
    // the neutralised path every refusal names (#1246 m2). The shown form
    // is capped as a whole at UntrustedText.TextCap: a name that would take
    // it past the cap is not joined, the path ends with the cut marker
    // instead (`Cut`), and the entries below a cut path are shown as it.
    private readonly record struct Place(string Path, string Shown, bool Cut)
    {
        // The place of the tree's own root, by its full path: UntrustedText.Show
        // caps it already, and a shown form longer than the cap is a cut one.
        public static Place Root(string full)
        {
            string shown = UntrustedText.Show(full);
            return new Place(full, shown, shown.Length > UntrustedText.TextCap);
        }

        // The place of an entry of this directory, by its raw name
        // (NUL-terminated).
        public Place Child(byte[] name)
        {
            ReadOnlySpan<byte> raw = name.AsSpan(0, name.Length - 1);
            string path = Path + "/" + Encoding.UTF8.GetString(raw);
            string? shown = Cut ? null : UntrustedText.JoinName(Shown, raw);
            if (shown is not null)
            {
                return new Place(path, shown, Cut: false);
            }

            return new Place(path, Cut ? Shown : Shown + UntrustedText.CutMarker, Cut: true);
        }
    }

    // The kernel's own getdents64 for this architecture.
    private static long Number()
        => RuntimeInformation.ProcessArchitecture is Architecture.Arm64 ? SysGetdents64Arm64 : SysGetdents64X64;

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods.
    // The attributes are UnixStat's (the class comment there): libc
    // through source-generated marshalling, the System32 search-path
    // flag; the names are raw bytes. SetLastError is true: the delete tells a gone
    // name (ENOENT) from a refused one by the errno.
    private static partial class UnsafeNativeMethods
    {
        // libc's unlinkat: the removal of a name in an open directory, by
        // the name the directory holds.
        // The name is the raw bytes, NUL-terminated (#1246 m6).
        [LibraryImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int UnlinkAt(UnixDescriptor directory, ReadOnlySpan<byte> path, int flags);

        // The kernel's getdents64, reached through libc's `syscall` - the
        // generic syscall interface every Linux libc exports, the way the
        // stat read's variant reaches the kernel's newfstatat (UnixStat's
        // class comment). The arguments are the kernel's own: (fd, the
        // buffer of the records, the size of the buffer).
        [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial long Getdents64(long number, UnixDescriptor directory, ReadOnlySpan<byte> buffer, nuint count);
    }
}
