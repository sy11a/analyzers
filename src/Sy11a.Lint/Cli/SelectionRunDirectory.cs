using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli;

// Per #499 and the plan in issue #499: the affected run owns a per-run
// directory under `<base>/artifacts/sy11a-lint/<run-id>`, inside the
// operator's own tree, so what MSBuild and NuGet read for the selection
// comes from the repository and not from some other user's tree in /tmp.
// The walk each reader does is its own, and is the one it does for the same
// projects without a selection: MSBuild takes the parent solution's directory
// for the `.slnf` kind (the selection is a filter and the solution it names
// is the target), the `.slnx` kind (a `*proj` target has no solution to name)
// is built with ImportDirectorySolutionProps/Targets=false so it imports no
// Directory.Solution.props / Directory.Solution.targets, and NuGet reads
// NuGet.config from each project's own directory upward. What would be read
// for the selection but never for a `--full` build of the same target is a
// chain file sitting between the run directory and the base, which is what
// FindForeignChainFile refuses; the two gate-owned directories therefore stay
// neutral. The folder ignores itself via a single-line
// `.gitignore` so the per-run files never get committed; stale sibling run
// dirs of killed runs are pruned after 24 h, but only when the sibling's
// name parses as a run id (Guid.TryParseExact, format "N" - the canonical
// 32-hex-character format), so nothing else under `artifacts/sy11a-lint/`
// is ever touched.
//
// Per #499 (part 4) and #880: the repository content is untrusted, so
// the layout must also refuse a base outside the repository (a `.slnf`
// whose `solution.path` resolves outside). The links on the way —
// `artifacts`, `artifacts/sy11a-lint`, its `.gitignore`, the selection
// files — are no longer probed by a guard of the run's own: every write
// the run makes into the tree goes through the shared link-safe write
// (#874), the run directory through TreeDirectory and every file
// through TreeReportFile, so one walk and one wording cover them.
// PruneStale also skips symlinked siblings so a recursive delete never
// follows one.
//
// Per #499 review: the chain-file refusal also covers a `global.json`
// sitting between the run directory and the base, because the SDK
// resolver starts its global.json search at the .slnx selection's own
// directory and walks upward; a `--full` build of the same .slnx-style
// target imports none, so it is part of the foreign chain.
internal static class SelectionRunDirectory
{
    private const string ArtifactsFolderName = "artifacts";
    private const string LintFolderName = "sy11a-lint";
    private const string GitIgnoreFileName = ".gitignore";
    private const string GitIgnoreContent = "*\n";
    private static readonly byte[] _gitIgnoreBytes = Encoding.UTF8.GetBytes(GitIgnoreContent);
    private static readonly TimeSpan _staleAfter = TimeSpan.FromHours(24);
    private static readonly string[] _foreignChainFiles =
        ["Directory.Solution.props", "Directory.Solution.targets", "NuGet.config", "global.json"];

    // Per #499 (review): the gate-owned folder the run directories live in,
    // and the folder a refusal message names when the selection could not be
    // written under it.
    public static string LintDirectory(string baseDirectory) =>
        Path.Combine(baseDirectory, ArtifactsFolderName, LintFolderName);

    // Per #499 (review): the full path of one run directory, computed before
    // anything is created. The caller keeps it so a Create that fails after
    // the directory exists still leaves a path to delete.
    public static string RunDirectoryPath(string baseDirectory, string runId) =>
        Path.GetFullPath(Path.Combine(LintDirectory(baseDirectory), runId));

    // The run directory and its refusal (#880): the path is always
    // handed back — a creation that fails after the directory exists
    // still leaves a path the caller can delete — and a null refusal
    // says the directory and its .gitignore went through and the prune
    // ran; a lint directory the prune cannot list is left to a later
    // run, not turned into a refusal (see PruneStale).
    public static (string RunDirectory, TreeWriteRefusal? Refusal) Create(string baseDirectory, string runId, DateTimeOffset now, string repositoryRoot)
    {
        string runDirectory = RunDirectoryPath(baseDirectory, runId);
        return (runDirectory, Create(runDirectory, repositoryRoot, now));
    }

    // The creation itself, at a path already computed (see
    // RunDirectoryPath): the directory through TreeDirectory, the
    // .gitignore through TreeReportFile — the shared walk refuses a
    // link below the root before anything is created and again after —
    // and the prune last, the order the first version had (#880).
    private static TreeWriteRefusal? Create(string runDirectory, string repositoryRoot, DateTimeOffset now)
    {
        TreeWriteRefusal? refusal = TreeDirectory.Create(runDirectory, repositoryRoot);
        if (refusal is not null)
        {
            return refusal;
        }

        string lintDirectory = Path.GetDirectoryName(runDirectory)!;
        refusal = EnsureGitIgnore(lintDirectory, repositoryRoot);
        if (refusal is not null)
        {
            return refusal;
        }

        PruneStale(lintDirectory, Path.GetFileName(runDirectory), now);
        return null;
    }

    // The .gitignore of the lint directory through the shared
    // link-safe write (#880): an unchanged one is left alone, and a
    // link standing where it belongs, or a directory that cannot hold
    // it, is the refusal the caller names with the one wording of
    // every gate. The unchanged test is one of the reads around the
    // shared write (#880 review): every .gitignore it cannot read is
    // handed to the same write, so the read never decides over the
    // path alone.
    private static TreeWriteRefusal? EnsureGitIgnore(string lintDirectory, string repositoryRoot)
    {
        string gitIgnorePath = Path.Combine(lintDirectory, GitIgnoreFileName);
        if (HardLinkRefusal(gitIgnorePath) is { } hardLink)
        {
            return hardLink;
        }

        if (IsUnchangedGitIgnore(gitIgnorePath, repositoryRoot))
        {
            return null;
        }

        return TreeReportFile.Write(gitIgnorePath, repositoryRoot, stream => stream.Write(_gitIgnoreBytes, 0, _gitIgnoreBytes.Length));
    }

    // Per #601: the symlink walk does not see a hard link, so a .gitignore
    // with a second name (link count above one) is refused on Linux, where
    // the gate's lstat read names the count. Defence in depth: the shared
    // write replaces the file by a rename and writes nothing through it, but
    // a hard-linked .gitignore is shared with a file outside the run
    // directory, and a gate-owned file has no business having a second name.
    // A path that is not there, or a count the read could not give, is no
    // refusal here - the shared write that follows decides over the path.
    private static TreeWriteRefusal? HardLinkRefusal(string gitIgnorePath)
    {
        if (!OperatingSystem.IsLinux() || UnixStat.TryLinkCount(gitIgnorePath) is not > 1)
        {
            return null;
        }

        return new TreeWriteRefusal(
            $"{gitIgnorePath} has more than one hard link; it is shared with a file outside the run directory, so the run refuses it",
            $"a hard link stands on the report path inside the repository: {gitIgnorePath}");
    }

    // True when the .gitignore is there and already holds the one line
    // the run writes. A link standing where the file belongs, or on its
    // way below the repository root, is never read: it is "changed", so
    // the shared write that follows refuses it with the one wording of
    // every gate — a committed link to /dev/zero or a FIFO can neither
    // hang or fill the run nor answer "unchanged" from a target outside
    // the tree (#880 review; master refused any link up front, and the
    // read must not give that refusal back).
    //
    // The read is the gate's one link-safe read of an untrusted tree
    // (TreeFileRead, #1044): the walk below the root and the file are
    // opened by descriptor with O_NOFOLLOW, the file only when its name
    // says a regular file with one name of at most the line's two bytes,
    // with O_NONBLOCK, and the bytes come from the descriptor whose own
    // fstat was compared with the name's answer. The length check and
    // the read are therefore one file: the window the earlier
    // check-the-length-then-open-by-path read had (PR #1038 delta nit 3)
    // — a FIFO or a link swapped in between the two — is closed by the
    // kernel. Every answer but the read of the two exact bytes is
    // "changed" (a file the run cannot read, a host the read cannot run
    // on — Windows among them — included): the shared write that
    // follows decides over the path, and an unchanged-but-unreadable
    // file is merely rewritten.
    // The walk of the way stays in front of the read: a path the
    // caller spelled through an alias of the root is refused by the read
    // as outside the root (the read answers OutsideRoot, which this caller
    // maps to "changed"), and the walk holds the way to the tree's
    // boundary the way it always did.
    private static bool IsUnchangedGitIgnore(string gitIgnorePath, string repositoryRoot)
    {
        if (TreeLinkWalk.FirstObstruction(gitIgnorePath, repositoryRoot) is not null)
        {
            return false;
        }

        TreeFileReadResult read = TreeFileRead.ReadRegular(gitIgnorePath, repositoryRoot, _gitIgnoreBytes.Length);
        return read.Kind is TreeFileReadKind.Read && read.Bytes.Span.SequenceEqual(_gitIgnoreBytes);
    }

    internal static void PruneStale(string lintDirectory, string currentRunId, DateTimeOffset now)
    {
        if (!Directory.Exists(lintDirectory))
        {
            return;
        }

        DateTime threshold = now.UtcDateTime - _staleAfter;

        // Per the #880 review: the enumeration of the siblings is one
        // of the reads around the shared write, and a lint directory
        // that cannot be listed — unreadable, or gone between the
        // exists-check above and here — ends the prune, not the run:
        // the prune is housekeeping of killed runs, and a workspace
        // that held the run's own directory and .gitignore is not
        // refused over a step a later run can do.
        string[] siblings;
        try
        {
            siblings = [.. Directory.EnumerateDirectories(lintDirectory)];
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            return;
        }

        foreach (string sibling in siblings)
        {
            string name = Path.GetFileName(sibling);
            if (string.Equals(name, currentRunId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!Guid.TryParseExact(name, "N", out _))
            {
                continue;
            }

            TryPruneSibling(sibling, threshold);
        }
    }

    // One sibling that parses as a run id, every read of it inside the
    // try that guards the delete (#880 review): a sibling whose state
    // the file system will not tell — a timestamp that cannot be read,
    // a link state that cannot be inspected — is left to a later run,
    // not an exception out of the prune.
    private static void TryPruneSibling(string sibling, DateTime threshold)
    {
        try
        {
            if (Directory.GetLastWriteTimeUtc(sibling) >= threshold)
            {
                return;
            }

            // Per #499 (part 4): never follow a link into a recursive delete.
            // A sibling whose name parses as a run id is still a symlinked
            // directory the repository owner placed here; the delete belongs
            // to the owner, not to a follow-the-link recursive wipe.
            if (IsSymlink(sibling))
            {
                return;
            }

            Directory.Delete(sibling, recursive: true);
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
        }
    }

    public static string? FindForeignChainFile(string baseDirectory)
    {
        string[] probe =
        [
            Path.Combine(baseDirectory, ArtifactsFolderName),
            Path.Combine(baseDirectory, ArtifactsFolderName, LintFolderName),
        ];
        foreach (string directory in probe)
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            string? refusal = FirstForeignChainFile(directory, baseDirectory);
            if (refusal is not null)
            {
                return refusal;
            }
        }

        return null;
    }

    // The first foreign chain file of one probed directory, or the
    // refusal of a directory the run cannot read (the #880 review's
    // third read around the shared write): the probe is all the run
    // knows of the chain the selection's build would read, so it fails
    // closed — a Directory.Solution.* / NuGet.config / global.json the
    // enumeration never saw would be read by the build all the same.
    private static string? FirstForeignChainFile(string directory, string baseDirectory)
    {
        string[] files;
        try
        {
            files = [.. Directory.EnumerateFiles(directory)];
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            return $"{directory} cannot be read for foreign chain files; the affected run refuses to write there";
        }

        foreach (string file in files)
        {
            string fileName = Path.GetFileName(file);
            foreach (string foreign in _foreignChainFiles)
            {
                if (string.Equals(fileName, foreign, StringComparison.OrdinalIgnoreCase))
                {
                    return $"{file} sits between the affected selection and {baseDirectory}; a --full build never reads it, so the affected run refuses it";
                }
            }
        }

        return null;
    }

    // Per #499 (part 4) and #880: refuses the affected run before Create runs
    // when the selection's base directory lies outside the repository (a `.slnf`
    // whose `solution.path` resolves outside) or the base or the repository
    // cannot be resolved at all (a link cycle, a chain of more than 40 links,
    // access denied on a link). The links between the base and the per-run
    // directory are no longer probed here: the shared link-safe write refuses
    // them, with the one wording of every gate, before anything is created.
    // Returns the reason message when the layout is unsafe, null when safe.
    public static string? FindUnsafeLayout(string baseDirectory, string repositoryRoot)
    {
        if (PathHelper.ResolveFinal(baseDirectory) is not { Length: > 0 } resolvedBase
            || PathHelper.ResolveFinal(repositoryRoot) is not { Length: > 0 } resolvedRoot)
        {
            return $"the affected selection's base directory {baseDirectory} or the repository {repositoryRoot} cannot be resolved ({PathHelper.UnresolvableReason}); the affected run refuses to write there";
        }

        return PathHelper.IsUnder(resolvedBase, resolvedRoot) || PathHelper.PathsEqual(resolvedBase, resolvedRoot)
            ? null
            : $"the affected selection's base directory {baseDirectory} is outside the repository {repositoryRoot}; the affected run refuses to write there";
    }

    // Per #499 (part 4): one workspace-refusal entry point so
    // RunSelectedProjectsAsync keeps one SY-WORKSPACE block instead of
    // two. The layout check runs first (a base outside the repository
    // is the more security-sensitive condition); the chain-file check
    // then catches a Directory.Solution.* / NuGet.config / global.json
    // sitting between the selection and the base. The first non-null
    // message wins; the links on the way are the shared write's to
    // refuse (#880).
    internal static string? FindRefusal(string baseDirectory, string repositoryRoot) =>
        FindUnsafeLayout(baseDirectory, repositoryRoot) ?? FindForeignChainFile(baseDirectory);

    private static bool IsSymlink(string path)
    {
        FileSystemInfo info = new FileInfo(path);
        return info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    // Per #499 (review): the whole workspace preparation the affected run needs
    // before its build: the layout and chain-file refusals, the run directory,
    // the selection file and the hash of the bytes just written. A workspace
    // that cannot hold any of it — a FILE named `artifacts` where the folder
    // belongs, a read-only checkout, a link on the way — is a Refusal (the
    // SY-WORKSPACE report the caller writes), not an internal error: the
    // operator can act on it. #880: the refusals of the writes are the shared
    // link-safe write's own, the one wording of every gate. #880 (review):
    // the reads around the shared write convert their IO failures in their
    // own place — the .gitignore read-back hands a path it cannot read to
    // the shared write, the chain-file probe refuses a directory it cannot
    // read, and the prune ends quietly over a lint directory it cannot
    // list — so an IO failure of the preparation never escapes this method
    // as an exception: it is the Refusal, or a step the run can do without.
    // RunDirectory comes back on the refusal paths too when the run
    // directory had already been created, so the caller deletes it either
    // way; the path is computed before anything is created, so a Create
    // that fails after the directory exists still returns one. #880
    // (review): the outer IO catch below is the backstop that promise
    // rests on — a step whose reads stayed outside the small tries is
    // the Refusal all the same, and the run directory comes back with
    // it; the path computation sits inside the try too (the r880d
    // review's one-line tightening), so a GetFullPath that throws is
    // that Refusal and not a crash, with a null RunDirectory — nothing
    // was created yet. This lives here, not in CheckCommand, because
    // that orchestrator sits at its SYA0103 coupling ceiling and may not name
    // the two IO exception types (case 0003 R-050, the same split
    // BannedSymbolsCopyCheck / PostRestoreClosureGate). The .slnf read that
    // resolves the parent solution stays in the caller, once (#601): it
    // throws AffectedException (a SY-GRAPH report), and parentSolution
    // arrives resolved, so nothing in here reads the .slnf again.
    internal static (string? RunDirectory, string? SelectionPath, string? SelectionHash, string? Refusal) Prepare(
        string baseDirectory,
        string repositoryRoot,
        string graphTarget,
        string parentSolution,
        IReadOnlyList<SelectedProject> selected)
    {
        string? runDirectory = null;

        // Per #880 (review): the backstop of the whole preparation — the
        // steps above turned their own IO failures into refusals, and
        // this catch is what guarantees nothing else escapes as a
        // crash; whatever step still throws is the Refusal, and the run
        // directory is handed back so the caller deletes what was
        // created, with the one-line frame of the IO kinds.
        try
        {
            // The run directory path, the first step the try owns: the
            // computation itself (see the comment above) is inside the
            // backstop, before anything is created.
            runDirectory = RunDirectoryPath(baseDirectory, Guid.NewGuid().ToString("N"));

            // Per #499 (part 4): the first refusal wins, before anything is
            // created; nothing has to be cleaned up on that path.
            if (FindRefusal(baseDirectory, repositoryRoot) is { } refusal)
            {
                return (RunDirectory: null, SelectionPath: null, SelectionHash: null, Refusal: refusal);
            }

            // #880: the writes go through the shared link-safe write, so a link
            // on the way, a directory that cannot be created and a write that
            // does not go through are the one refusal of every gate; the run
            // directory path is handed back on those paths too, so the caller
            // deletes what was created.
            if (Create(runDirectory, repositoryRoot, DateTimeOffset.UtcNow) is { } createRefusal)
            {
                return (RunDirectory: runDirectory, SelectionPath: null, SelectionHash: null, Refusal: SelectionRefusal(createRefusal, baseDirectory));
            }

            (string selectionPath, TreeWriteRefusal? selectionRefusal) =
                SelectionFile.Write(runDirectory, graphTarget, parentSolution, selected, repositoryRoot);
            return selectionRefusal is null
                ? (runDirectory, selectionPath, Hash(selectionPath), Refusal: null)
                : (RunDirectory: runDirectory, SelectionPath: null, SelectionHash: null, Refusal: SelectionRefusal(selectionRefusal, baseDirectory));
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            return (RunDirectory: runDirectory, SelectionPath: null, SelectionHash: null, Refusal: SelectionFrame(baseDirectory, ex.Message));
        }
    }

    // The refusal line of a write the preparation refused, one line
    // whatever the write hit (#880 review): the link and unreadable
    // kinds are their own one-line reasons, and the IO kinds — whose
    // message is the raw, possibly multi-line text of the exception —
    // keep the frame that names the lint directory, the wording the
    // SY-WORKSPACE report always had.
    private static string SelectionRefusal(TreeWriteRefusal refusal, string baseDirectory)
    {
        bool ioKind = refusal.Reason.StartsWith(TreeWriteMessages.DirectoryReason, StringComparison.Ordinal)
            || refusal.Reason.StartsWith(TreeWriteMessages.WriteReason, StringComparison.Ordinal);
        return ioKind ? SelectionFrame(baseDirectory, refusal.Message) : refusal.Reason;
    }

    // The frame of an IO failure, the one the SY-WORKSPACE report
    // always carried: the lint directory and the first line of what
    // the exception said.
    private static string SelectionFrame(string baseDirectory, string message) =>
        $"the affected selection could not be written under {LintDirectory(baseDirectory)}: {FirstLine(message)}";

    // The first line of a message, whatever the exception said after it.
    private static string FirstLine(string message)
    {
        int newline = message.IndexOf('\n', StringComparison.Ordinal);
        return (newline < 0 ? message : message[..newline]).TrimEnd();
    }

    // The IO pair the workspace steps raise - a FILE named `artifacts` where
    // the folder belongs, a read-only checkout, a dangling link's read-back,
    // a directory that cannot be listed.
    private static bool IsIoFailure(Exception ex) => ex is IOException or UnauthorizedAccessException;

    public static void Delete(string runDirectory)
    {
        try
        {
            Directory.Delete(runDirectory, recursive: true);
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
        }
    }

    public static string? Hash(string path) => FileSha256.ComputeOrNull(path);
}
