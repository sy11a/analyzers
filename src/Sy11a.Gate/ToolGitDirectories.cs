using System.Security.Cryptography;
using System.Text;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// #1441: the repository's git state, closed in sy11a-arch's tool sandboxes
// (the restore, ToolRestoreSandbox, and the workspace load,
// ToolLoadSandbox). Both bind the repository writable, and the code they run
// (restore-time and design-time targets, inline tasks, generators) could
// rewrite what the gate reads from git once they ended: the --affected
// change set (GitChanges against the base, origin/master by default), the
// SYA1201 clone baseline and the coupling log. A rewritten ref
// (refs/remotes/origin/master moved to HEAD) or loose object (git does not
// re-hash what it reads, so the base commit's tree can be swapped) shrinks
// the change set, and the forbidden edge or the clone on the dropped lines
// is never judged: a false green. Neither sandbox needs to write there: the
// restore writes obj/ and the packages folder, the load obj/ and the run
// directory, and a target that reads git (SourceLink, a versioning task)
// only reads it. So the git directories are bound read-only, after the
// writable repository (BuildSandboxArguments mounts the read-only binds
// last):
//   - `<repository>/.git` a directory (a main checkout): that directory;
//   - `<repository>/.git` a file (a linked worktree or a submodule, the
//     `gitdir: <path>` pointer git writes): the file itself, so the code
//     cannot point git at a directory of its own; the git directory it
//     names; and that directory's common directory (the `commondir` file
//     git writes in a linked worktree's git directory, relative to it), which
//     holds the refs and the objects. A git directory inside the common
//     directory is covered by the common directory's bind. A `.git`
//     directory with a `commondir` file of its own is followed the same
//     way: git honours that file in any git directory;
//   - no `.git` in the repository: git's discovery walks up from it (the
//     gate's git reads run in the repository with no GIT_DIR and no
//     GIT_CEILING_DIRECTORIES, BoundedGit), so the first parent with a
//     `.git` is closed the same way, and every directory below it - all of
//     them up to `/` for a target outside git - gets absence pins
//     (SandboxRootPin.TakeAbsent) of its `.git` and of the HEAD git
//     requires of a bare repository, compared before the sandbox starts
//     and after it ended: code that plants either (a directory, a
//     `gitdir:` file, a link, a HEAD beside planted objects/ and refs/)
//     for a later git read to find is refused before that read. A HEAD
//     already there, below the first `.git`, is refused at plan time: the
//     code could complete it into a bare repository.
// Each git directory must resolve as its own spelling (PathSpelling, #1404):
// git follows the spelling the pointer files hold, and a link on that
// spelling the code could repoint would lead the host's git elsewhere. The
// repository must resolve as its own spelling too: git searches the real
// path of its working directory (getcwd), so a repository spelled through
// a link would have the gate close one chain while git searched another.
// Every directory of the walk, every parent of the repository up to `/`
// (a relative pointer steps `..` over them), every git directory and
// every directory above a git directory is pinned without following a
// link at it (SandboxRootPin.TakeUnlinked), and the `.git` pointer file by
// its lstat identity and its content (TakeFile), compared before the sandbox starts and after it
// ended, so a directory the code moved away and replanted through
// --dev-bind / /, or replaced by a link to its new place, is refused
// before the gate reads git. A `.git` that is a
// link, anything but a directory or a regular file, a pointer that is not
// git's, too long, unreadable or not canonical, a git directory that is missing, and one
// that is or contains the repository (its bind would close the repository) are
// refused (BuildSandboxException, SY-SANDBOX), never skipped: a git state
// the gate cannot close is one it cannot trust after the sandbox.
internal static class ToolGitDirectories
{
    private const string GitEntry = ".git";

    private const string GitDirPrefix = "gitdir: ";

    private const string CommonDirFile = "commondir";

    // The file git requires of a directory it takes for a bare repository.
    private const string BareHead = "HEAD";

    private const string PinRemedy = "keep the repository and its git directories in place while the gate runs";

    private const string AbsentRemedy = "run the gate on a target inside a git checkout, or on one with no git state above it that its code could plant";

    // A pointer file git writes holds one path; a longer one is not git's.
    private const int MaxPointerBytes = 4096;

    private const string Reference = "(decision 0009, #1441)";

    // A pointer's bytes decoded strictly: invalid UTF-8 throws instead of
    // becoming U+FFFD, which would name a path git never reads (#1441).
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // The read-only paths and the pins that close the repository's git
    // state in one plan; `repository` is the plan's normalised repository.
    // The walk is git's own discovery (the gate's git reads start in the
    // repository with no GIT_DIR and no ceiling, BoundedGit): from the
    // repository up to the file system root, the first directory with a
    // `.git` holds the git state; every directory below it gets absence
    // pins of its `.git` and of the HEAD that would make it a bare
    // repository to git. Git walks the REAL path of its working directory
    // (getcwd), so the repository must resolve as its own spelling, and
    // every level of the walk is pinned without following a link at it
    // (TakeUnlinked): a level renamed away and replaced by a link to its
    // new place moves git's search and fails that pin.
    internal static ToolClosedPaths Close(string repository, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxSubject);
        PathSpelling.RequireResolvesAsOwnSpelling(
            repository,
            "the repository",
            $"git searches the repository's real path for its git state after {sandboxSubject}, and the gate closes and pins that search by the spelling",
            "name the repository by its real path");
        List<SandboxRootPin> pins = [];
        for (string? level = repository; !string.IsNullOrEmpty(level); level = Path.GetDirectoryName(level))
        {
            pins.Add(SandboxRootPin.TakeUnlinked(level, string.Equals(level, repository, StringComparison.Ordinal) ? "the repository" : "a directory git's discovery walks from the repository", PinRemedy));
            string entry = Path.Join(level, GitEntry);
            if (IsPresent(entry, sandboxSubject))
            {
                GitLayout layout = Layout(entry, level, repository, sandboxSubject);
                pins.AddRange(layout.Files.Select(file => SandboxRootPin.TakeFile(file.Path, "the repository's git pointer", PinRemedy, file.ContentSha256)));
                pins.AddRange(ChainPins([repository], pins, "the repository", "a parent of the repository"));
                pins.AddRange(ChainPins(layout.Directories, pins, "the repository's git directory", "a directory above the repository's git directory"));
                return new ToolClosedPaths([.. layout.Files.Select(file => file.Path), .. layout.Directories], pins);
            }

            string head = Path.Join(level, BareHead);
            if (IsPresent(head, sandboxSubject))
            {
                throw new BuildSandboxException($"{head} exists where the repository {repository} has no `{GitEntry}`; git would take {level} for a bare repository once it also holds objects/ and refs/, which {sandboxSubject}'s code could plant, so the gate cannot trust its later git reads of the repository {Reference}");
            }

            pins.Add(SandboxRootPin.TakeAbsent(entry, $"the `{GitEntry}` git would find above or at the repository", AbsentRemedy));
            pins.Add(SandboxRootPin.TakeAbsent(head, "the bare-repository HEAD git would find above or at the repository", AbsentRemedy));
        }

        return new ToolClosedPaths([], pins);
    }

    // The pins of each of `starts` and of every directory above it up to
    // the file system root, each read without following a link at it
    // (TakeUnlinked); a level pinned already is not pinned twice. Git
    // reaches a git directory by the spelling its pointer holds, and a
    // RELATIVE pointer (a nested submodule's `gitdir: ../../.git/modules/
    // ...`, a worktree with worktree.useRelativePaths) against the real
    // path of the directory that holds the `.git`, stepping `..` over
    // the physical parents: so every parent of the repository and of each
    // git directory is pinned, and a parent renamed away and replaced by a
    // link fails its pin.
    private static List<SandboxRootPin> ChainPins(IReadOnlyList<string> starts, IReadOnlyList<SandboxRootPin> taken, string selfWhat, string aboveWhat)
    {
        HashSet<string> pinned = [with(StringComparer.Ordinal), .. taken.Where(pin => pin.Unlinked && !pin.File).Select(pin => pin.Path)];
        List<SandboxRootPin> pins = [];
        foreach (string start in starts)
        {
            for (string? level = start; !string.IsNullOrEmpty(level); level = Path.GetDirectoryName(level))
            {
                if (pinned.Add(level))
                {
                    pins.Add(SandboxRootPin.TakeUnlinked(level, string.Equals(level, start, StringComparison.Ordinal) ? selfWhat : aboveWhat, PinRemedy));
                }
            }
        }

        return pins;
    }

    // Whether an entry is at `path`, read without following a link; a
    // read that cannot tell, and a link, are refusals: git would follow
    // the link, and the gate cannot close what it names.
    private static bool IsPresent(string path, string sandboxSubject)
    {
        (bool isLink, bool missing, string? unreadable) = ComponentLinkRead.Read(path);
        if (unreadable is { } reason)
        {
            throw new BuildSandboxException($"{path} cannot be read ({reason}); {sandboxSubject} cannot keep the repository's git state read-only {Reference}");
        }

        if (isLink)
        {
            throw new BuildSandboxException($"{path} is a link; {sandboxSubject} binds the repository writable and cannot tell which git state the host reads after it; replace the link with what it names {Reference}");
        }

        return !missing;
    }

    // `owner` is the directory that holds the `.git` (the repository, or
    // the first of its parents git finds one in).
    private static GitLayout Layout(string entry, string owner, string repository, string sandboxSubject)
    {
        uint mode = UnixStat.TryLStat(entry) is { } facts
            ? facts.Mode
            : throw new BuildSandboxException($"the repository's {GitEntry} {entry} cannot be read (lstat failed); {sandboxSubject} cannot keep the repository's git state read-only {Reference}");
        if (UnixStat.IsDirectory(mode))
        {
            return new GitLayout([], GitDirectories(OwnSpelling(entry, sandboxSubject), repository, sandboxSubject));
        }

        if (!UnixStat.IsRegular(mode))
        {
            throw new BuildSandboxException($"the repository's {GitEntry} {entry} is {UnixStat.KindWord(mode)}, neither a git directory nor git's pointer file; {sandboxSubject} cannot keep the repository's git state read-only {Reference}");
        }

        (string pointer, string pointerSha256) = ReadPointer(entry, sandboxSubject);
        if (!pointer.StartsWith(GitDirPrefix, StringComparison.Ordinal) || pointer.Length == GitDirPrefix.Length)
        {
            throw new BuildSandboxException($"the repository's {GitEntry} file {entry} does not hold git's `{GitDirPrefix}<path>` pointer; {sandboxSubject} cannot tell which git directory the host reads {Reference}");
        }

        string gitDirectory = OwnSpelling(Pointed(pointer[GitDirPrefix.Length..], owner, entry, sandboxSubject), sandboxSubject);
        return new GitLayout([new GitPointer(entry, pointerSha256)], GitDirectories(gitDirectory, repository, sandboxSubject));
    }

    // A git directory and the common directory its `commondir` file
    // names: git honours that file in any git directory, the `.git`
    // directory of a checkout included, so both shapes follow it. The
    // common directory alone when the git directory lies inside it.
    private static string[] GitDirectories(string gitDirectory, string repository, string sandboxSubject)
    {
        string commonDirectory = CommonDirectory(Path.Join(gitDirectory, CommonDirFile), gitDirectory, sandboxSubject);
        RequireNotCoveringRepository(gitDirectory, repository, sandboxSubject);
        RequireNotCoveringRepository(commonDirectory, repository, sandboxSubject);
        return PathHelper.EqualsOrUnder(gitDirectory, commonDirectory, StringComparison.Ordinal)
            ? [commonDirectory]
            : [commonDirectory, gitDirectory];
    }

    // The common directory a linked worktree's git directory names in its
    // `commondir` file (relative to the git directory, as git reads it), or
    // the git directory itself when there is none (a submodule, a
    // `--separate-git-dir` checkout).
    private static string CommonDirectory(string commonFile, string gitDirectory, string sandboxSubject)
    {
        (bool isLink, bool missing, string? unreadable) = ComponentLinkRead.Read(commonFile);
        if (missing)
        {
            return gitDirectory;
        }

        if (unreadable is not null || isLink || UnixStat.TryLStat(commonFile) is not { } facts || !UnixStat.IsRegular(facts.Mode))
        {
            throw new BuildSandboxException($"the git directory's {CommonDirFile} {commonFile} is not a regular file the gate can read; {sandboxSubject} cannot tell which common git directory the host reads {Reference}");
        }

        (string common, _) = ReadPointer(commonFile, sandboxSubject);
        if (common.Length is 0)
        {
            throw new BuildSandboxException($"the git directory's {CommonDirFile} {commonFile} is empty; {sandboxSubject} cannot tell which common git directory the host reads {Reference}");
        }

        return OwnSpelling(Pointed(common, gitDirectory, commonFile, sandboxSubject), sandboxSubject);
    }

    // The full path a pointer names, relative to `basePath` when it is not
    // absolute (as git takes it); a value no path can be made of (a NUL),
    // and one that is not canonical (RequireCanonical), is a refusal.
    private static string Pointed(string value, string basePath, string file, string sandboxSubject)
    {
        RequireCanonical(value, file, sandboxSubject);
        return SandboxReadGuard.Refusing(
            () => Path.GetFullPath(value, basePath),
            ex => $"the git pointer {file} names no usable path: {ex.Message}; {sandboxSubject} cannot tell which git directory the host reads {Reference}");
    }

    // #1441: Path.GetFullPath collapses `x/../` and drops `.` by text,
    // while the kernel walks the pointer's segments in turn: through `x`,
    // which no pin covers (ChainPins pins the parents of the resolved
    // path, not `x`), so code that made `x` a link would lead the host's
    // git to a directory the gate never closed. Git writes canonical
    // pointers (an absolute path, or a run of `..` and then names), so a
    // value whose segments are not a run of leading `..` followed by plain
    // names - a `.` segment, a `..` after a name, an empty segment (a
    // doubled or trailing slash) - is refused. An absolute value is held to
    // the same rule after its root. The leading `..` run is safe: it steps
    // over physical parents of a directory that resolves as its own
    // spelling, and those parents are pinned.
    private static void RequireCanonical(string value, string file, string sandboxSubject)
    {
        string relative = value is ['/', .. string rest] ? rest : value;
        bool named = false;
        foreach (string segment in relative.Split('/'))
        {
            if (segment is "" or "." || (named && segment is ".."))
            {
                throw new BuildSandboxException($"the git pointer {file} names `{value}`, which is not a canonical path (a `.` or empty segment, or a `..` after a name); the kernel walks segments the gate's resolution of it skips, and those are never pinned; {sandboxSubject} cannot tell which git directory the host reads {Reference}");
            }

            named |= segment is not "..";
        }
    }

    // One pointer file, its trailing '\n' and '\r' removed, and the SHA-256
    // (lowercase hex) of the bytes it was parsed from, so a pin of the file
    // holds the content judged here (#1441); more than MaxPointerBytes, or a
    // read that fails, is a refusal. Git (read_gitfile_gently,
    // get_common_dir_noenv) trims ONLY trailing '\n' and '\r': a trailing
    // space or tab is part of the path it resolves, so trimming any other
    // whitespace would have the gate close `/x/wt` while git read `/x/wt `.
    // Bytes that are not valid UTF-8, and a control character left after
    // the trim (a NUL ends git's C string early, a tab or an inner newline
    // is a byte the gate's reading may not share with git's), are refused:
    // the gate cannot stand behind the path git resolves from them.
    private static (string Text, string ContentSha256) ReadPointer(string file, string sandboxSubject)
    {
        byte[] buffer = new byte[MaxPointerBytes + 1];
        int read;
        try
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException($"the git pointer {file} cannot be read: {ex.Message}; {sandboxSubject} cannot tell which git directory the host reads {Reference}", ex);
        }

        if (read > MaxPointerBytes)
        {
            throw new BuildSandboxException($"the git pointer {file} is longer than {MaxPointerBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)} bytes, so it is not git's; {sandboxSubject} cannot tell which git directory the host reads {Reference}");
        }

        string text = SandboxReadGuard.Refusing(
            () => _strictUtf8.GetString(buffer, 0, read),
            ex => $"the git pointer {file} is not valid UTF-8: {ex.Message}; {sandboxSubject} cannot tell which git directory the host reads {Reference}").TrimEnd('\n', '\r');
        if (text.Any(c => char.IsControl(c)))
        {
            throw new BuildSandboxException($"the git pointer {file} holds a control character after its trailing line ends, so the gate cannot read it as git resolves it; {sandboxSubject} cannot tell which git directory the host reads {Reference}");
        }

        return (text, Convert.ToHexStringLower(SHA256.HashData(buffer.AsSpan(0, read))));
    }

    private static string OwnSpelling(string directory, string sandboxSubject)
    {
        string normalised = Path.TrimEndingDirectorySeparator(directory);
        PathSpelling.RequireResolvesAsOwnSpelling(
            normalised,
            "the repository's git directory",
            $"{sandboxSubject} binds it read-only by its spelling, and the host's git reads it by that spelling after the sandbox",
            "keep the repository's git directories at paths reached without links");
        return normalised;
    }

    // A git directory that is or contains the repository cannot be bound
    // read-only without closing the writable repository (and under the
    // read-only $HOME the argument builder would drop the bind instead,
    // leaving the git state writable), so it is refused.
    private static void RequireNotCoveringRepository(string directory, string repository, string sandboxSubject)
    {
        if (!PathHelper.EqualsOrUnder(repository, directory, StringComparison.Ordinal))
        {
            return;
        }

        throw new BuildSandboxException($"the repository's git directory {directory} is or contains the repository {repository}; {sandboxSubject} binds the repository writable and cannot keep that git directory read-only {Reference}");
    }

    // The pointer files and the git directories one repository's git state
    // is read from.
    private sealed record GitLayout(IReadOnlyList<GitPointer> Files, IReadOnlyList<string> Directories);

    // A pointer file and the SHA-256 of the bytes ReadPointer parsed.
    private sealed record GitPointer(string Path, string ContentSha256);
}
