using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Test.Cli;

// The link-safe read of one file of a directory the run's sandbox got
// writable (#884). Two directories answer that description: the
// sandboxed small-tier test process gets its results directory under
// artifacts/sy11a-test/run as its ONE writable bind (R-071), and the
// mutate run's Stryker sandbox gets its per-run directory as the one
// writable bind of its own — inside both runs the repository's own test
// hosts, the same adversary with write access to the very directory the
// file is later read from with host privileges. Everything in those
// directories after a run is untrusted: a test can plant a symlink to a
// file elsewhere on the host — a plain read would follow it and quote
// the target's bytes into the report — or a FIFO, whose open a plain
// read never returns from. Every read the tool makes of those
// directories after a run — the TRX of the first run and of the retry,
// the Cobertura reports, the Stryker mutation report — goes through
// here.
//
// The shape is the house's (#794 / #781): the way to the file is walked
// for links first (TreeLinkWalk — a link at a directory on the way or at
// the file itself is refused before anything is opened, with the walk's
// wording), then the file is read through the gate's one link-safe read
// of an untrusted tree (Sy11a.Gate.FileTree's TreeFileRead, #1041): a
// chain of directory descriptors opened with O_NOFOLLOW, the file's name
// read without following it — only a REGULAR file with one name, within
// the caller's bound, is opened at all; a symlink, a FIFO, a socket, a
// directory, a device or a hard link refuses — then the open itself with
// O_NOFOLLOW and O_NONBLOCK, and the open descriptor compared with the
// name's answer before a byte is read. The walk is no lock, but the read
// no longer needs one: a link or a FIFO swapped in after the walk is
// refused by the kernel at the open (the window #1041 item 2 named is
// closed, not narrowed), and the bytes are read from the descriptor that
// was checked, at most the size its own fstat answered.
//
// Only ENOENT and ENOTDIR are the missing answer (#1041 item 3); every
// other failure — EACCES, EIO, a lock another process holds — is a
// refusal. A host the read cannot run on (another operating system, an
// unknown architecture, a libc without the exports) refuses it, fail
// closed: a results file the tool cannot inspect is one it must not
// open.
internal static class RunResultFile
{
    // What one TRX may weigh: MTP writes one row per test of the ONE
    // project whose run owns the directory, with the first line of each
    // failure's message, and the tier time bounds (TestTierLimit) bound
    // the tests a run can write rows for; the biggest honest project
    // stays far under this. A file past the bound is not one the writer
    // wrote, and the read refuses it instead of quoting it.
    internal const long MaxTrxFileBytes = 64L * 1024 * 1024;

    // What one Cobertura report may weigh: coverlet lists every method
    // and every line of the one project the run instruments, one report
    // per results directory. The same reasoning as the TRX bound, one
    // power of two higher for the per-line rows.
    internal const long MaxCoberturaFileBytes = 128L * 1024 * 1024;

    // What one mutation report may weigh: pinned Stryker writes the
    // source of every mutated file once and one entry per mutant of the
    // ONE production project the pair run mutates, with per mutant the
    // tests that cover it. The same reasoning as the TRX bound, two
    // powers of two higher for the source text and the per-mutant rows.
    internal const long MaxMutationReportFileBytes = 256L * 1024 * 1024;

    // The text of one results file, or the refusal of why it was not
    // read. The order of the steps is the one the class comment names:
    // the walk, then the link-safe read; a step that refuses says so with
    // the file named relative to the root the caller gave — the
    // repository for the results reads, the per-run directory for the
    // mutation report — and never with anything of a link's target.
    internal static RunResultRead TryRead(string path, string untrustedRoot, long cap)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(untrustedRoot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cap);

        // The walk first (#794): a link on the way to the file, or at the
        // file itself, refuses before anything is opened. The sandbox
        // gets this tree writable, so a link below the root is not the
        // caller's choice the way it is above it.
        TreeObstruction? obstruction = TreeLinkWalk.FirstObstruction(path, untrustedRoot);
        if (obstruction is { } found)
        {
            return RunResultRead.Refuse(found.Unreadable
                ? $"{Relative(path, untrustedRoot)}: the way to it cannot be inspected; the read treats it as a link"
                : $"{Relative(path, untrustedRoot)}: {found.Named} is a symbolic link; the read refuses to follow it");
        }

        return Worded(TreeFileRead.ReadRegular(path, untrustedRoot, cap), path, untrustedRoot, cap);
    }

    // The answer of the link-safe read in this read's own words: the text
    // of a read file, the missing answer of a gone one, and a refusal
    // naming the file relative to the caller's root for every other kind.
    // The BOM the honest writers may write in front of the XML is
    // stripped the way File.ReadAllText strips it, so the parsers see the
    // same text they always did.
    private static RunResultRead Worded(TreeFileReadResult read, string path, string untrustedRoot, long cap)
    {
        string name = Relative(path, untrustedRoot);
        string bound = cap.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return read.Kind switch
        {
            TreeFileReadKind.Read => RunResultRead.Read(WithoutBom(Encoding.UTF8.GetString(read.Bytes.Span))),
            TreeFileReadKind.Gone => RunResultRead.Gone(),
            TreeFileReadKind.Link => RunResultRead.Refuse(
                $"{name}: {Relative(read.Detail, untrustedRoot)} is a symbolic link; the read refuses to follow it"),
            TreeFileReadKind.NotRegular => RunResultRead.Refuse($"{name} is {read.Detail}, not a regular file; the read refuses it"),
            TreeFileReadKind.SecondName => RunResultRead.Refuse(
                $"{name} has more than one hard link; a results file has one name, so the read refuses it"),
            TreeFileReadKind.TooLarge => RunResultRead.Refuse(
                $"{name} is past the {bound}-byte bound of this results file kind; the read refuses it"),
            TreeFileReadKind.Changed => RunResultRead.Refuse(
                $"{name} changed between its check and its open; the read refuses it"),
            TreeFileReadKind.Unreadable => RunResultRead.Refuse($"{name} cannot be read: {read.Detail}"),
            TreeFileReadKind.OutsideRoot => RunResultRead.Refuse($"{name} is outside the run directory {read.Detail}; the read refuses it"),
            _ => RunResultRead.Refuse($"{name}: {read.Detail}"),
        };
    }

    private static string WithoutBom(string text) => text.Length > 0 && text[0] is '\uFEFF' ? text[1..] : text;

    // The file named the way the reports name it: relative to the root
    // the caller gave, as spelled outside it.
    private static string Relative(string path, string untrustedRoot)
        => PathHelper.IsUnder(path, untrustedRoot) ? PathHelper.ToRepoRelative(path, untrustedRoot) : path;
}
