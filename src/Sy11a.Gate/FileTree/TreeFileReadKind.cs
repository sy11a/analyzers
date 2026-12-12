namespace Sy11a.Gate.FileTree;

// What the link-safe read of the tree answered.
public enum TreeFileReadKind
{
    // The file was a regular file with one name within the bound; the
    // bytes are in the answer.
    Read,

    // The file, or a directory on its way, is not there (ENOENT, ENOTDIR).
    Gone,

    // A symbolic link at the file or on its way below the root; the
    // read never followed it.
    Link,

    // The file is a FIFO, a socket, a device or a directory.
    NotRegular,

    // The file has more than one name (a hard link).
    SecondName,

    // The file is past the caller's bound.
    TooLarge,

    // The file that was opened is not the file that was checked: it was
    // swapped between the two.
    Changed,

    // The open, the lock or the read failed with an errno other than
    // the gone ones.
    Unreadable,

    // The read cannot run on this host.
    Unsupported,

    // The path is not spelled strictly below the root the caller named
    // (#1220): the way to it would start outside the tree, where no
    // O_NOFOLLOW walk holds, so the read refuses it before anything is
    // opened.
    OutsideRoot,
}
