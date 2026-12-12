using System.Globalization;
using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Affected;

public static class GitChanges
{
    private const string OriginHeadHint =
        "Hint: set it with `git remote set-head origin --auto` or pass --base <ref>.";

    private const string MergeBaseHint =
        "Hint: in CI fetch full history (fetch-depth: 0) or pass --base <ref>.";

    private const string SparseAddHint = "Hint: a sparse checkout needs git >= 2.35 (git add --sparse).";

    private static readonly string[] _originHeadArgs = ["rev-parse", "--abbrev-ref", "origin/HEAD"];
    private static readonly string[] _untrackedArgs = ["ls-files", "--others", "--exclude-standard", "-z"];
    private static readonly string[] _sparseCheckoutArgs = ["config", "--bool", "core.sparseCheckout"];
    private static readonly string[] _workingTreeArgs = ["ls-files", "-z", "--cached", "--others", "--exclude-standard"];

    // `git add -N` takes its paths on the command line, and Windows caps the
    // whole command line at 32 767 characters; chunks of at most this many
    // characters of paths, always with at least one path in them, keep the
    // command within it even for hundreds of deep paths.
    private const int MaxAddPathsCharactersPerCommand = 8000;

    // What one git of these reads may answer and how long it may run. Both
    // are generous on purpose - a diff of a large change or a listing of a
    // large tree is real output, a hashing of a big working tree real time -
    // and finite: a git that outruns them is killed with its tree and the
    // read fails as AffectedException instead of waiting for ever.
    private const long MaxOutputBytes = 512L * 1024 * 1024;

    private static readonly TimeSpan _deadline = TimeSpan.FromMinutes(10);

    // The same comparison as GetAsync: the working tree against the merge base,
    // with zero context lines, so every hunk's head side names the head lines
    // the change touches. Renames are split into a deletion plus a whole-file
    // addition unless detectRenames is set: then -M makes git follow them and a
    // renamed file counts by its edited head lines, under its new path. Past
    // diff.renameLimit (the user's config or git's default) git silently stops
    // detecting and falls back to delete+add, so the new file still counts as
    // WholeFile: fail-closed. A binary file renamed with edits prints rename
    // from/to and then `Binary files ... differ`, no hunks, so it reports like
    // a pure rename (new path, no ranges); source files are never binary. An
    // unstaged plain mv leaves the new path untracked, so this diff cannot
    // pair it: it counts as a WholeFile untracked file, fail-closed like
    // renameLimit. GetChangedLinesPairingMovesAsync, the entry the
    // --affected callers use, closes that hole with a temp index and
    // intent-to-add entries.
    public static async Task<ChangedLines> GetChangedLinesAsync(
        string repositoryRoot,
        string baseSha,
        bool detectRenames,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        RefuseOptionLikeRef(baseSha);

        // The diff hashes the working tree, so the repository's filter
        // drivers are defused first (#911), before any file is read.
        IReadOnlyList<string> filterDrivers = await NeutralizeFilterDriversAsync(repositoryRoot, ct).ConfigureAwait(false);

        (Dictionary<string, ChangedFileLines> files, _) = await DiffWorkingTreeFilesAsync(
            repositoryRoot, baseSha, detectRenames, tempIndex: null, filterDrivers, ct).ConfigureAwait(false);

        foreach (string path in await ListUntrackedPathsAsync(repositoryRoot, ct).ConfigureAwait(false))
        {
            files[path] = new ChangedFileLines(WholeFile: true, []);
        }

        return new ChangedLines(files, repositoryRoot);
    }

    // The same comparison as the overload above, with a temporary copy of
    // the index, so that an unstaged plain `mv old.cs new.cs` counts as the
    // rename it is (#731). The new path is untracked, and git pairs a rename
    // only between paths the index knows, so the diff above cannot see the
    // pair and counts the moved file as wholly changed. Here the untracked
    // files get intent-to-add entries in the copy, git's -M pairs them with
    // the deleted paths, and the moved file counts by its edited head lines,
    // under its new path.
    // The write contract is the one GetWorkingTreeChangeAsync has: nothing
    // is written into the repository - no index, no objects, no hooks. The
    // copy of the index, the fresh objects directory and the empty hooks
    // directory live under tempDirectory and go away with the call.
    // What still counts as wholly changed: a rename past diff.renameLimit,
    // a rename git does not pair (below its 50% similarity threshold) and
    // every untracked file that is not a rename destination - a new, an
    // empty or a binary file stays fail-closed, exactly as the overload
    // above has it.
    // A tracked file deleted from the working tree and a similar new
    // untracked file pair as a rename here, the same as they do in a
    // committed diff with -M: the pair is reported as the rename, not as
    // a deletion plus a whole-file addition.
    public static async Task<ChangedLines> GetChangedLinesThroughTempIndexAsync(
        string repositoryRoot,
        string baseSha,
        string tempDirectory,
        CancellationToken ct)
        => (await GetChangedLinesAndRenamesThroughTempIndexAsync(repositoryRoot, baseSha, tempDirectory, ct).ConfigureAwait(false)).Lines;

    // The same read, with the rename pairs git -M found (#752): the normalised
    // head path of each renamed file maps to the raw base path git printed.
    // Only pairs git made appear; a new file elsewhere is never a pair.
    public static async Task<(ChangedLines Lines, IReadOnlyDictionary<string, string> Renames)> GetChangedLinesAndRenamesThroughTempIndexAsync(
        string repositoryRoot,
        string baseSha,
        string tempDirectory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(tempDirectory);

        RefuseOptionLikeRef(baseSha);

        // The contract hands us an existing directory: CreateDirectory
        // below would silently make a missing one (and its parents)
        // anywhere on disk, so a typo is an error, not a side effect.
        if (!Directory.Exists(tempDirectory))
        {
            throw new AffectedException($"temp directory {tempDirectory} does not exist");
        }

        // The index copy, the objects and the hooks directory are written
        // under it: a directory inside the repository would put them into
        // its tree, the line GetChangedLinesPairingMovesAsync holds for the
        // root it makes itself (R-004) and this public entry holds for one
        // handed in (#761).
        if (!AffectedTempRoot.IsOutside(tempDirectory, repositoryRoot))
        {
            throw new AffectedException($"the temporary directory {tempDirectory} lies inside the repository {repositoryRoot}; the diff writes nothing into the repository's tree; pass a temp directory outside the repository");
        }

        // The untracked paths are collected from the one listing the
        // intent-to-add entries are built from, so no file can drop out
        // between two listings: a file created after the first one would
        // otherwise be neither added nor counted. An entry that ends with
        // '/' is an embedded repository, which git lists as a directory: it
        // is refused as an intent-to-add entry - the add would make it a
        // gitlink, and the diff would then fail on it - and it counts as
        // wholly changed below, as it did before the temp index.
        HashSet<string> untracked = [with(StringComparer.Ordinal)];

        (Dictionary<string, ChangedFileLines> files, IReadOnlyDictionary<string, string> renames) = await DiffWithTempIndexAsync(
            repositoryRoot,
            baseSha,
            path =>
            {
                untracked.Add(path);
                return !path.EndsWith('/', StringComparison.Ordinal);
            },
            tempDirectory,
            ct).ConfigureAwait(false);

        // A rename destination keeps the ranges the diff gave it; every other
        // untracked file counts as wholly changed, as it does without the
        // temp index.
        foreach (string path in untracked)
        {
            if (!renames.ContainsKey(path))
            {
                files[path] = new ChangedFileLines(WholeFile: true, []);
            }
        }

        return (new ChangedLines(files, repositoryRoot), renames);
    }

    // The entry the --affected callers use (#731): it owns the temp root, so
    // a caller needs no workspace namespace and no temp-root handling of its
    // own. The temp root lies outside the repository's tree (R-004): the diff
    // writes its index copy and its objects into it, and it goes away with
    // the read, whatever the read's outcome.
    public static async Task<ChangedLines> GetChangedLinesPairingMovesAsync(
        string repositoryRoot,
        string baseSha,
        string tempPrefix,
        CancellationToken ct)
        => (await GetChangedLinesAndRenamesPairingMovesAsync(repositoryRoot, baseSha, tempPrefix, ct).ConfigureAwait(false)).Lines;

    // The same entry, with the rename pairs (#752), see
    // GetChangedLinesAndRenamesThroughTempIndexAsync.
    public static async Task<(ChangedLines Lines, IReadOnlyDictionary<string, string> Renames)> GetChangedLinesAndRenamesPairingMovesAsync(
        string repositoryRoot,
        string baseSha,
        string tempPrefix,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string tempRoot;
        bool outside;
        try
        {
            outside = AffectedTempRoot.TryCreateOutside(repositoryRoot, tempPrefix, out tempRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AffectedException("cannot create a temporary directory for the diff: " + ex.Message, ex);
        }
        catch (BuildSandboxException ex)
        {
            // #1388: a TMPDIR the temp root must not be made under (spelled
            // or resolved through a link inside the repository, relative,
            // unresolvable) is the sandbox's refusal, not git's.
            throw new AffectedException(ex.Message, AffectedException.SandboxRuleId, ex);
        }

        if (!outside)
        {
            throw new AffectedException($"the temporary directory {tempRoot} lies inside the repository {repositoryRoot}; the diff writes nothing into the repository's tree; {AffectedTempRoot.TmpdirHint}");
        }

        try
        {
            return await GetChangedLinesAndRenamesThroughTempIndexAsync(repositoryRoot, baseSha, tempRoot, ct).ConfigureAwait(false);
        }
        finally
        {
            AffectedTempRoot.Delete(tempRoot);
        }
    }

    // The untracked files of the working tree, repository-relative and
    // '/'-normalised: the paths the diff does not see, so every one of them
    // counts as wholly changed unless it is a rename destination.
    private static async Task<List<string>> ListUntrackedPathsAsync(
        string repositoryRoot,
        CancellationToken ct)
    {
        string untrackedOutput = await RunGitAsync(
            repositoryRoot,
            _untrackedArgs,
            hint: string.Empty,
            tempIndex: null,
            ct).ConfigureAwait(false);

        return [.. SplitNullSeparated(untrackedOutput)
            .Select(static p => NormalizePath(p))
            .Where(static p => !string.IsNullOrEmpty(p)),];
    }

    // The diff through a temporary copy of the index, the sequence both
    // rename-aware reads share: the copy, the accepted untracked files as
    // intent-to-add entries in it, and the diff that git's -M then reads.
    // The copy is ours alone and goes away with the call, whatever happens.
    private static async Task<(Dictionary<string, ChangedFileLines> Files, IReadOnlyDictionary<string, string> Renames)> DiffWithTempIndexAsync(
        string repositoryRoot,
        string baseSha,
        Func<string, bool> includeUntracked,
        string tempDirectory,
        CancellationToken ct)
    {
        TempIndex tempIndex = await PrepareTempIndexAsync(repositoryRoot, tempDirectory, ct).ConfigureAwait(false);
        try
        {
            // One read of the repository's filter drivers for the whole
            // sequence (#911): the add and the diff below both hash the
            // working tree, the copy, the read-tree and the ls-files do
            // not, so only those two carry the settings.
            IReadOnlyList<string> filterDrivers = await NeutralizeFilterDriversAsync(repositoryRoot, ct).ConfigureAwait(false);

            await CreateTempIndexAsync(repositoryRoot, tempIndex, ct).ConfigureAwait(false);
            await AddUntrackedWithIntentToAddAsync(repositoryRoot, tempIndex, includeUntracked, filterDrivers, ct).ConfigureAwait(false);

            return await DiffWorkingTreeFilesAsync(
                repositoryRoot, baseSha, detectRenames: true, tempIndex, filterDrivers, ct).ConfigureAwait(false);
        }
        finally
        {
            DeleteTempIndex(tempIndex);
        }
    }

    // The working tree against a base ref, seen through the diff only — no
    // untracked-files loop. The caller that passes an index file made the
    // untracked files it counts part of the diff already (intent-to-add), and
    // the ones it does not count must not appear here at all.
    // The -c options pin the diff format against the repository's and the
    // user's git config: quotePath would octal-escape non-ASCII paths,
    // noprefix/mnemonicPrefix would change or drop the a/ b/ prefixes,
    // relative would move the paths, and external diff or textconv drivers
    // would replace the hunks. The forced src/dst prefixes make the a/ b/
    // stripping in ParseDiffPath always right.
    // --ignore-submodules=dirty is the flag, not a config value, because
    // a hostile submodule.<name>.ignore=none of the config overrides
    // config: a submodule whose only change is its own dirty work tree is
    // no longer a changed path, while a submodule moved to another commit
    // still is.
    // The filter-driver settings lead the arguments (#911): this diff
    // hashes the working tree, and a .gitattributes `filter=x` with a
    // filter.x.clean/process of the config would run when git re-hashes a
    // stat-dirty file. Defused, git reads every file as stored — in a
    // git-lfs repository that means pointer files in the hunks, the price
    // of no program of the code under review running.
    private static async Task<(Dictionary<string, ChangedFileLines> Files, IReadOnlyDictionary<string, string> Renames)> DiffWorkingTreeFilesAsync(
        string repositoryRoot,
        string baseSha,
        bool detectRenames,
        TempIndex? tempIndex,
        IReadOnlyList<string> filterDriverSettings,
        CancellationToken ct)
    {
        string diffOutput = await RunGitAsync(
            repositoryRoot,
            [
                .. NeutralizingConfigArguments(filterDriverSettings),
                "-c", "core.quotePath=false",
                "diff", "-U0", detectRenames ? "-M" : "--no-renames", "--no-color",
                "--no-ext-diff", "--no-textconv", "--no-relative",
                "--ignore-submodules=dirty",
                "--src-prefix=a/", "--dst-prefix=b/",
                baseSha,
            ],
            hint: string.Empty,
            tempIndex,
            ct).ConfigureAwait(false);

        return ParseUnifiedDiff(diffOutput);
    }

    // The arguments of the `git cat-file blob <sha>:<path>` that reads a
    // file's text at a ref. They are exposed so that the git gate's own
    // reader (Sy11a.Git) checks the very list this read runs: the check
    // and the read cannot drift apart.
    public static IReadOnlyList<string> CatFileBlobArguments(string sha, string path)
        => ["cat-file", "blob", $"{sha}:{path}"];

    // A file's text at a ref, or null when the path names no file there:
    // it is not in the tree, or it is a directory or a submodule.
    public static async Task<string?> ReadAtAsync(
        string repositoryRoot,
        string sha,
        string path,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(sha);
        ArgumentNullException.ThrowIfNull(path);

        RefuseOptionLikeRef(sha);

        string stepLabel = $"git cat-file blob {sha}:{path}";

        // The blob is read with `git cat-file blob <sha>:<path>`: the type
        // is asked for, so a path that names a tree (a directory) or a
        // commit (a submodule) is an error exit and not the listing that
        // `git show` prints for it.
        // `cat-file` reads no pathspecs of its own, so the argument is the
        // revision it is and needs no `--` to say so: a path that holds a
        // glob character (`a?.txt`, `a*.txt`, `a[1].txt`) and names no
        // object is an error (exit 128), never a pathspec that git reads
        // and answers with nothing.
        GitCommandResult result = await ExecuteGitAsync(
            repositoryRoot,
            CatFileBlobArguments(sha, path),
            tempIndex: null,
            ct).ConfigureAwait(false);
        if (result.ExitCode is 0)
        {
            return result.StandardOutput;
        }

        // The read failed: the path may name no file, the rev may not
        // resolve, or git may have failed for another reason.
        // The check runs only here, on the failure path, so a read that
        // worked still costs exactly one git call.
        if (await IsNoFileAtAsync(repositoryRoot, sha, path, ct).ConfigureAwait(false))
        {
            return null;
        }

        throw new AffectedException(
            string.Create(CultureInfo.InvariantCulture, $"{stepLabel} failed (exit {result.ExitCode}): {FormatStderr(result.StandardError)}"));
    }

    // The arguments of the `git ls-tree` that lists one path at a rev:
    // exposed for the same reason as CatFileBlobArguments, so that the
    // git gate's reader checks the very list this read runs.
    // The global `--literal-pathspecs` leads them: it only narrows what
    // git matches, so the path is never read as a pattern, and the check
    // of the reader takes it as the one global option it allows.
    public static IReadOnlyList<string> LsTreePathArguments(string sha, string path)
        => ["--literal-pathspecs", "ls-tree", "--full-tree", "-z", sha, "--", path];

    // Whether there is no file at the path at the rev: the path is not in
    // the tree, or it names a tree (a directory) or a commit (a submodule)
    // - neither of the two is a file, and neither has a blob to read.
    // The answer comes from the exit code and from the type of the entry
    // the listing prints, never from git's message text: that text differs
    // across git versions and locales, so a match on it is a guess where an
    // exit code is a fact - a wording this build does not know would turn a
    // missing path into an error, or a real error into a silent "no such
    // file".
    // `git ls-tree --full-tree -z <sha> -- <path>` lists the path at the
    // rev. It reads trees only, never a blob, so a partial clone
    // (`--filter=blob:none`) whose blob cannot be fetched cannot make an
    // existing path look missing: the entry is in the tree all the same.
    // The pathspec is literal, so a `*` or a `?` in a name is a name and
    // not a pattern.
    // Exit 0 and no entry: the path is missing, and the caller answers
    // null. Exit 0 and an entry of type `tree` or `commit`: a directory or
    // a submodule, no file either, and the caller answers null too. Exit 0
    // and an entry of type `blob`: a file is there, the read failed for a
    // reason of its own, and the caller throws. A non-zero exit: the rev
    // does not resolve or the tree cannot be read, and the caller throws
    // too.
    // The entry must be the path that was asked for: a path with a
    // trailing slash (`src/`) makes the listing print the children of the
    // directory, and the type of a child says nothing about the directory
    // itself - a first child that is a blob and a first child that is a
    // tree would give two different answers for one path. An entry for
    // another path is not understood, and what is not understood is not
    // "no file": the caller fails closed.
    // The rev cannot look like an option: ReadAtAsync refuses a sha that
    // starts with '-'.
    private static async Task<bool> IsNoFileAtAsync(
        string repositoryRoot,
        string sha,
        string path,
        CancellationToken ct)
    {
        GitCommandResult result = await ExecuteGitAsync(
            repositoryRoot,
            LsTreePathArguments(sha, path),
            tempIndex: null,
            ct).ConfigureAwait(false);

        // A listing that failed tells nothing: the rev may not resolve, the
        // tree may not be readable. The caller fails closed.
        if (result.ExitCode is not 0)
        {
            return false;
        }

        string? entry = SplitNullSeparated(result.StandardOutput).FirstOrDefault();
        if (entry is null)
        {
            // No entry: the path is not in the tree at that rev.
            return true;
        }

        // The type of the entry decides: a `blob` is a file, a `tree` a
        // directory and a `commit` a submodule. An entry that does not
        // parse, or an entry for another path than the one that was asked
        // for, is not understood, and what is not understood is not "no
        // file": the caller fails closed.
        return LsTreeEntry.ReadType(entry, path) is LsTreeType.Tree or LsTreeType.Commit;
    }

    // The arguments of the `git ls-tree -r --name-only -z <sha>` that
    // lists every path tracked at a ref: exposed for the same reason as
    // CatFileBlobArguments, so that the git gate's reader checks the
    // very list this read runs.
    public static IReadOnlyList<string> LsTreeFilesArguments(string sha)
        => ["ls-tree", "-r", "--name-only", "-z", sha];

    // Every path tracked at a ref, repository-relative and normalised to
    // forward slashes. An empty tree yields an empty list, not an error.
    public static async Task<IReadOnlyList<string>> ListFilesAtAsync(
        string repositoryRoot,
        string sha,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(sha);

        RefuseOptionLikeRef(sha);

        string output = await RunGitAsync(
            repositoryRoot,
            LsTreeFilesArguments(sha),
            hint: string.Empty,
            tempIndex: null,
            ct).ConfigureAwait(false);

        IReadOnlyList<string> paths = [.. SplitNullSeparated(output)
            .Select(static p => NormalizePath(p))
            .Where(static p => !string.IsNullOrEmpty(p)),];
        return paths;
    }

    // Every path git sees in the working tree: tracked files plus untracked,
    // not-ignored ones. Ignored files (build output, fixture copies) never
    // count. `--cached` also lists tracked files deleted from the working
    // tree, so only paths whose file exists on disk are kept. Repository-
    // relative, normalised to forward slashes, de-duplicated.
    public static async Task<IReadOnlyList<string>> ListWorkingTreeFilesAsync(
        string repositoryRoot,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string output = await RunGitAsync(
            repositoryRoot,
            _workingTreeArgs,
            hint: string.Empty,
            tempIndex: null,
            ct).ConfigureAwait(false);

        List<string> paths = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string path in SplitNullSeparated(output)
            .Select(static p => NormalizePath(p))
            .Where(static p => !string.IsNullOrEmpty(p)))
        {
            if (!seen.Add(path))
            {
                continue;
            }

            if (File.Exists(PathHelper.CombineUnderRoot(repositoryRoot, path)))
            {
                paths.Add(path);
            }
        }

        return paths;
    }

    public static async Task<ChangeSet> GetAsync(
        string repositoryRoot,
        string? baseRef,
        CancellationToken ct)
    {
        ChangeSetParts parts = await GetPartsAsync(repositoryRoot, baseRef, ct).ConfigureAwait(false);
        return parts.ToChangeSet(ownArtifactsPrefix: null);
    }

    // The change set of an `--affected` run of the gate tool
    // `ownArtifactsTool` (#1372): the untracked files under that tool's
    // artifacts root (ToolArtifactsRoot, `artifacts/<tool>/`) are the
    // output of an earlier run, not a change, and are left out. Only that
    // root, only untracked files and only plain output: a tracked file
    // under it, an untracked build input under it (a full-build reason, a
    // source or project file), and every file under any other root, still
    // count.
    public static async Task<ChangeSet> GetAsync(
        string repositoryRoot,
        string? baseRef,
        string ownArtifactsTool,
        CancellationToken ct)
    {
        string ownArtifactsPrefix = ToolArtifactsRoot.RelativePrefixOf(ownArtifactsTool);
        ChangeSetParts parts = await GetPartsAsync(repositoryRoot, baseRef, ct).ConfigureAwait(false);
        return parts.ToChangeSet(ownArtifactsPrefix);
    }

    // The resolved base and the two raw git lists a change set is made
    // of: the paths changed against the base (tracked) and the untracked
    // files.
    private sealed record ChangeSetParts(string BaseRef, string BaseSha, string DiffOutput, string UntrackedOutput)
    {
        // The change set: every changed path and every untracked file but
        // the run output under `ownArtifactsPrefix` (null leaves none out).
        // The prefix is tested on the raw git entry, before NormalizePath:
        // an untracked root file literally named `artifacts\<tool>\X` is
        // not under the root and still counts. An untracked file under the
        // root that is a build input by AffectedSelector's own reading (a
        // full-build reason, a source or project file) still counts too:
        // fail closed, only plain run output is left out.
        public ChangeSet ToChangeSet(string? ownArtifactsPrefix)
        {
            IEnumerable<string> untrackedRaw = SplitNullSeparated(UntrackedOutput);
            if (ownArtifactsPrefix is not null)
            {
                untrackedRaw = untrackedRaw.Where(raw => !IsOwnRunOutput(raw, ownArtifactsPrefix));
            }

            IEnumerable<string> untracked = untrackedRaw.Select(static p => NormalizePath(p));

            List<string> changedFiles = [.. SplitNullSeparated(DiffOutput)
                .Select(static p => NormalizePath(p))
                .Concat(untracked)
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),];

            return new ChangeSet(BaseRef, BaseSha, changedFiles);
        }

        private static bool IsOwnRunOutput(string rawUntracked, string ownArtifactsPrefix)
        {
            return rawUntracked.StartsWith(ownArtifactsPrefix, StringComparison.Ordinal)
                && !AffectedSelector.IsBuildInputFile(rawUntracked);
        }
    }

    private static async Task<ChangeSetParts> GetPartsAsync(
        string repositoryRoot,
        string? baseRef,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        RefuseOptionLikeRef(baseRef);

        string resolvedBaseRef = !string.IsNullOrEmpty(baseRef)
            ? baseRef
            : await RunRequiredGitAsync(repositoryRoot, _originHeadArgs, OriginHeadHint, ct).ConfigureAwait(false);

        string baseSha = await RunRequiredGitAsync(
            repositoryRoot,
            ["merge-base", "HEAD", resolvedBaseRef],
            MergeBaseHint,
            ct).ConfigureAwait(false);

        // --ignore-submodules=dirty as a flag, not a config value (a
        // hostile submodule.<name>.ignore=none overrides config): a
        // submodule whose only change is its own dirty work tree is no
        // longer a changed path, while a submodule moved to another
        // commit still is.
        // The diff hashes the working tree, so the repository's filter
        // drivers are defused first (#911): a .gitattributes `filter=x`
        // with a filter.x.clean/process of the config would run when git
        // re-hashes a stat-dirty file; defused, the file is read as
        // stored.
        IReadOnlyList<string> filterDrivers = await NeutralizeFilterDriversAsync(repositoryRoot, ct).ConfigureAwait(false);
        string diffOutput = await RunGitAsync(
            repositoryRoot,
            [.. NeutralizingConfigArguments(filterDrivers), "diff", "--name-only", "--no-renames", "-z", "--ignore-submodules=dirty", baseSha],
            hint: string.Empty,
            tempIndex: null,
            ct).ConfigureAwait(false);

        string untrackedOutput = await RunGitAsync(
            repositoryRoot,
            _untrackedArgs,
            hint: string.Empty,
            tempIndex: null,
            ct).ConfigureAwait(false);

        return new ChangeSetParts(resolvedBaseRef, baseSha, diffOutput, untrackedOutput);
    }

    // Profile mode (R-010/R-011): the change from merge-base(HEAD, <base>)
    // to the working tree — committed, staged and unstaged changes, plus the
    // untracked files includeUntracked accepts. Renames count even when
    // unstaged, because every call here that reads or writes the index but
    // the base resolution runs against a TEMPORARY COPY of the index
    // (outside the repository), in which the accepted untracked files get
    // intent-to-add entries; git's -M then pairs `mv old.cs new.cs` plus a
    // one-line edit as that one line. The write contract is exactly this:
    // our own calls write nothing into the repository — no index, no
    // objects, no hooks run. Git may refresh the index a diff is given,
    // but here that is the copy; the objects those calls write (the empty
    // blob `add -N` records) go to a directory under tempDirectory through
    // GIT_OBJECT_DIRECTORY, the user's object database stays readable as
    // the GIT_ALTERNATE_OBJECT_DIRECTORIES alternate, and core.hooksPath
    // points at an empty directory. The user's `.gitattributes` filter
    // drivers no longer run either (#911): every driver the repository's
    // config names is defused before the add and the diff, so the
    // intent-to-add and stat-dirty files are read as stored — in a
    // git-lfs repository that means pointer files in the diff, and no
    // clean filter of the code under review writes anywhere (a git-lfs
    // one into .git/lfs/objects). What still applies is git's own EOL
    // conversion (core.autocrlf, eol, working-tree-encoding), which
    // starts no program.
    // A modified submodule never counts as changed, the same as
    // GetChangedLinesAsync: it diffs as a gitlink — one Subproject hunk
    // under the submodule's directory path, a directory here and so never a
    // source file, with no paths for the files inside it. The gitlink entry
    // carries ChangedFileLines.IsGitlink, so the import widening
    // (ProfileImportedChange) treats every tracked import under it as a
    // whole new file.
    public static async Task<WorkingTreeChange> GetWorkingTreeChangeAsync(
        string repositoryRoot,
        string baseRef,
        Func<string, bool> includeUntracked,
        string tempDirectory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(includeUntracked);
        ArgumentNullException.ThrowIfNull(tempDirectory);

        RefuseOptionLikeRef(baseRef);

        // The contract hands us an existing directory: CreateDirectory below
        // would silently make a missing one (and its parents) anywhere on
        // disk, so a typo is an error, not a side effect.
        if (!Directory.Exists(tempDirectory))
        {
            throw new AffectedException($"temp directory {tempDirectory} does not exist");
        }

        // The index copy, the objects and the hooks directory are written
        // under it: a directory inside the repository would put them into
        // its tree, the line GetChangedLinesPairingMovesAsync holds for the
        // root it makes itself (R-004) and this public entry holds for one
        // handed in (#761).
        if (!AffectedTempRoot.IsOutside(tempDirectory, repositoryRoot))
        {
            throw new AffectedException($"the temporary directory {tempDirectory} lies inside the repository {repositoryRoot}; the diff writes nothing into the repository's tree; pass a temp directory outside the repository");
        }

        string baseSha = await ResolveWorkingTreeBaseShaAsync(repositoryRoot, baseRef, ct).ConfigureAwait(false);

        (Dictionary<string, ChangedFileLines> files, IReadOnlyDictionary<string, string> renames) = await DiffWithTempIndexAsync(
            repositoryRoot,
            baseSha,
            includeUntracked,
            tempDirectory,
            ct).ConfigureAwait(false);

        return new WorkingTreeChange(baseRef, baseSha, new ChangedLines(files, repositoryRoot))
        {
            Renames = renames,
        };
    }

    // No origin/HEAD fallback here: the base is the ref the caller named or
    // nothing. --verify --quiet resolves it and fails silently, so the error
    // names the ref ourselves; ^{commit} also peels an annotated tag to its
    // commit. The merge-base step is the one GetAsync uses, hint included.
    private static async Task<string> ResolveWorkingTreeBaseShaAsync(
        string repositoryRoot,
        string baseRef,
        CancellationToken ct)
    {
        string[] verifyArgs = ["rev-parse", "--verify", "--quiet", $"{baseRef}^{{commit}}"];
        GitCommandResult verified = await ExecuteGitAsync(
            repositoryRoot,
            verifyArgs,
            tempIndex: null,
            ct).ConfigureAwait(false);
        if (verified.ExitCode is not 0)
        {
            throw new AffectedException($"--base {baseRef} is not a commit in this repository");
        }

        return await RunRequiredGitAsync(
            repositoryRoot,
            ["merge-base", "HEAD", verified.StandardOutput.Trim()],
            MergeBaseHint,
            ct).ConfigureAwait(false);
    }

    // What a call against the temporary index carries besides its
    // arguments: the copy's path (set as GIT_INDEX_FILE), the fresh objects
    // directory those calls write to (GIT_OBJECT_DIRECTORY), the user's
    // real objects directory they read through
    // (GIT_ALTERNATE_OBJECT_DIRECTORIES) and the empty hooks directory they
    // point core.hooksPath at. ApplyTempIndexArguments applies them, plus
    // the -c settings that follow from them.
    // Public because the gate's one git wrapper takes it as an argument:
    // a parameter type has to be as visible as the method that takes it.
    // Only the gate builds one (PrepareTempIndexAsync): the constructor is
    // internal and the properties are get-only, with no `with` copy, so no
    // other assembly can hand RunGitAsync a TempIndex that points at the
    // real .git/index or at a hooks directory of its choosing - the copy is
    // always fresh, empty and outside the repository.
    public sealed class TempIndex
    {
        internal TempIndex(string indexPath, string objectsDirectory, string realObjectsDirectory, string hooksDirectory)
        {
            IndexPath = indexPath;
            ObjectsDirectory = objectsDirectory;
            RealObjectsDirectory = realObjectsDirectory;
            HooksDirectory = hooksDirectory;
        }

        // The path of the index copy (GIT_INDEX_FILE).
        public string IndexPath { get; }

        // The fresh objects directory the calls write to (GIT_OBJECT_DIRECTORY).
        public string ObjectsDirectory { get; }

        // The user's real objects directory the calls read through (GIT_ALTERNATE_OBJECT_DIRECTORIES).
        public string RealObjectsDirectory { get; }

        // The empty hooks directory core.hooksPath points at.
        public string HooksDirectory { get; }
    }

    // What the calls against the temporary index run on, before any content
    // is put in it: the copy's path, the fresh objects directory and the
    // empty hooks directory — the last two created under tempDirectory —
    // and the user's real objects directory they read through the
    // alternate.
    private static async Task<TempIndex> PrepareTempIndexAsync(
        string repositoryRoot,
        string tempDirectory,
        CancellationToken ct)
    {
        // `git rev-parse --git-path objects` names the user's object
        // database the way --git-path index names the user's index (see
        // CreateTempIndexAsync): relative to the repository root unless
        // absolute, and right in linked worktrees too. Resolved before
        // anything of ours exists, so a failure here leaves nothing
        // behind.
        string objectsOutput = await RunGitAsync(
            repositoryRoot,
            ["rev-parse", "--git-path", "objects"],
            hint: string.Empty,
            tempIndex: null,
            ct).ConfigureAwait(false);
        string objectsPath = objectsOutput.Trim();

        try
        {
            // GetFullPath makes the real objects directory absolute however
            // --git-path printed it, ready for the alternate entry
            // (FormatAlternateObjectsEntry).
            string realObjectsDirectory = Path.GetFullPath(
                Path.IsPathFullyQualified(objectsPath) ? objectsPath : Path.Combine(repositoryRoot, objectsPath));

            // The hooks directory stays empty for the whole call: the calls on
            // the copy point core.hooksPath at it (ApplyTempIndexArguments), so the
            // user's post-index-change hook finds no hook to run on them. The
            // objects directory is fresh and empty for those calls too: they
            // point GIT_OBJECT_DIRECTORY at it (ApplyTempIndexArguments), so
            // the objects they write — the empty blob `add -N` records —
            // never land in the user's object database.
            string indexPath = Path.GetFullPath(Path.Combine(tempDirectory, $"{Guid.NewGuid():N}.index"));
            string objectsDirectory = Path.GetFullPath(Path.Combine(tempDirectory, $"{Guid.NewGuid():N}.objects"));
            string hooksDirectory = Path.GetFullPath(Path.Combine(tempDirectory, $"{Guid.NewGuid():N}.hooks"));
            Directory.CreateDirectory(objectsDirectory);
            Directory.CreateDirectory(hooksDirectory);
            return new TempIndex(indexPath, objectsDirectory, realObjectsDirectory, hooksDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new AffectedException(
                $"preparing the temporary index under {tempDirectory} failed: {ex.Message}", ex);
        }
    }

    // `git rev-parse --git-path index` names the user's index: relative to
    // the repository root unless absolute, and right in linked worktrees
    // too. It is copied (not pointed at), so the writes git does land on the
    // copy only. A repository with no index file yet gets none created in
    // the repo: the copy is seeded from HEAD instead.
    private static async Task CreateTempIndexAsync(
        string repositoryRoot,
        TempIndex tempIndex,
        CancellationToken ct)
    {
        string output = await RunGitAsync(
            repositoryRoot,
            ["rev-parse", "--git-path", "index"],
            hint: string.Empty,
            tempIndex: null,
            ct).ConfigureAwait(false);

        string indexPath = output.Trim();
        try
        {
            string absolute = Path.IsPathFullyQualified(indexPath) ? indexPath : Path.Combine(repositoryRoot, indexPath);
            if (File.Exists(absolute))
            {
                File.Copy(absolute, tempIndex.IndexPath, overwrite: true);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A temp-index step can fail without a git exit code too (the
            // copy, the path resolution); wrapped the same way as a failing
            // git call, so a caller that turns AffectedException into its
            // exit code covers them as well.
            throw new AffectedException(
                $"creating the temporary index at {tempIndex.IndexPath} from {indexPath} failed: {ex.Message}", ex);
        }

        _ = await RunGitAsync(repositoryRoot, ["read-tree", "HEAD"], hint: string.Empty, tempIndex, ct).ConfigureAwait(false);
    }

    // Intent-to-add entries make the accepted untracked files new files in
    // the diff (so -M can pair them with deleted paths) while touching only
    // the temp index. The ones includeUntracked rejects are never added, so
    // they do not appear in the diff at all. The paths are names, not
    // patterns, so the add runs with --literal-pathspecs: read as pathspecs,
    // an untracked `a*.cs` would glob other files into the add, `[ab].cs`
    // would match `a.cs`, and `:(...)` is magic. Each add takes the path as
    // ls-files printed it; only includeUntracked sees the /-normalised
    // form, because on Linux `a\b.cs` is a legal file name and a
    // normalised add would fail on it. The diff parser keeps git's raw
    // path too, so such a file's ChangedLines key is `a\b.cs` while the
    // predicate judged `a/b.cs` — left as is. A file deleted between the
    // ls-files above and the add below makes the add fail — fail-closed,
    // the change is never silently skipped.
    // In a sparse checkout git refuses to add a path outside the cone
    // unless the add gets --sparse (git >= 2.35), so --sparse is passed
    // only when core.sparseCheckout is true, and a non-sparse repository
    // needs nothing newer. The add still touches only the temp index
    // (#766).
    // The filter-driver settings lead the arguments (#911): add -N hashes
    // nothing of the files it records, but a stat-dirty file of the copy
    // still goes through its clean/process filter when the add reads the
    // entries, so the drivers of the repository's config are defused.
    private static async Task AddUntrackedWithIntentToAddAsync(
        string repositoryRoot,
        TempIndex tempIndex,
        Func<string, bool> includeUntracked,
        IReadOnlyList<string> filterDriverSettings,
        CancellationToken ct)
    {
        string untrackedOutput = await RunGitAsync(
            repositoryRoot,
            _untrackedArgs,
            hint: string.Empty,
            tempIndex,
            ct).ConfigureAwait(false);

        List<string> rawPaths = [];
        foreach (string rawPath in SplitNullSeparated(untrackedOutput))
        {
            if (!string.IsNullOrEmpty(rawPath) && includeUntracked(NormalizePath(rawPath)))
            {
                rawPaths.Add(rawPath);
            }
        }

        // No untracked file to add: no add, and no extra git call either.
        if (rawPaths.Count is 0)
        {
            return;
        }

        bool sparse = await IsSparseCheckoutAsync(repositoryRoot, ct).ConfigureAwait(false);

        string[] addArguments = sparse
            ? [.. NeutralizingConfigArguments(filterDriverSettings), "--literal-pathspecs", "add", "--sparse", "-N", "--"]
            : [.. NeutralizingConfigArguments(filterDriverSettings), "--literal-pathspecs", "add", "-N", "--"];
        string hint = sparse ? SparseAddHint : string.Empty;

        int start = 0;
        while (start < rawPaths.Count)
        {
            int end = start + 1;
            int characters = rawPaths[start].Length;
            while (end < rawPaths.Count && characters + rawPaths[end].Length <= MaxAddPathsCharactersPerCommand)
            {
                characters += rawPaths[end].Length;
                end++;
            }

            _ = await RunGitAsync(
                repositoryRoot,
                [.. addArguments, .. rawPaths[start..end]],
                hint,
                tempIndex,
                ct).ConfigureAwait(false);
            start = end;
        }
    }

    // core.sparseCheckout read with git config --bool: exit 0 and "true" is a sparse checkout, exit 1 the key is unset, any other exit a failure.
    private static async Task<bool> IsSparseCheckoutAsync(string repositoryRoot, CancellationToken ct)
    {
        string stepLabel = "git " + string.Join(' ', _sparseCheckoutArgs);
        GitCommandResult result = await ExecuteGitAsync(
            repositoryRoot,
            _sparseCheckoutArgs,
            tempIndex: null,
            ct).ConfigureAwait(false);
        if (result.ExitCode is 1)
        {
            return false;
        }

        if (result.ExitCode is not 0)
        {
            throw new AffectedException(string.Create(
                CultureInfo.InvariantCulture,
                $"{stepLabel} failed (exit {result.ExitCode}): {FormatStderr(result.StandardError)}"));
        }

        return string.Equals(result.StandardOutput.Trim(), "true", StringComparison.Ordinal);
    }

    // The copy is ours alone; a killed git can leave `<index>.lock` behind,
    // so both go, whatever happened above — and the empty hooks directory
    // and the objects directory, with anything git wrote into it, with them.
    private static void DeleteTempIndex(TempIndex tempIndex)
    {
        TryDeleteFile(tempIndex.IndexPath);
        TryDeleteFile(tempIndex.IndexPath + ".lock");
        TryDeleteDirectory(tempIndex.ObjectsDirectory);
        TryDeleteDirectory(tempIndex.HooksDirectory);
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // A ref or rev that begins with `-` would reach git as an option of its
    // own; every entry point refuses one on sight, so the argument is always
    // read as the ref the caller meant.
    private static void RefuseOptionLikeRef(string? name)
    {
        if (name is not ['-', ..])
        {
            return;
        }

        throw new AffectedException($"--base must be a ref, got {name}");
    }

    private static async Task<string> RunRequiredGitAsync(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        string hint,
        CancellationToken ct)
    {
        string output = await RunGitAsync(repositoryRoot, arguments, hint, tempIndex: null, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(output))
        {
            throw new AffectedException(
                $"git {string.Join(' ', arguments)} returned no output. {hint}");
        }
        return output.Trim();
    }

    // The gate's one git wrapper: the call runs the argument list in the
    // repository and returns git's standard output. The hint is the advice
    // a failure message carries (empty for a call that has none).
    // The temporary index is the copy of the index the call runs on: null
    // for a call that reads the repository's own index, the copy for a call
    // against a temporary one. Every caller states it, so a call can never
    // pick one by accident.
    public static async Task<string> RunGitAsync(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        string hint,
        TempIndex? tempIndex,
        CancellationToken ct)
    {
        string stepLabel = "git " + string.Join(' ', arguments);
        string suffix = string.IsNullOrEmpty(hint) ? string.Empty : " " + hint;

        GitCommandResult result = await ExecuteGitAsync(repositoryRoot, arguments, tempIndex, ct).ConfigureAwait(false);
        ThrowIfGitFailed(result, stepLabel, suffix);

        return result.StandardOutput;
    }

    // The filter drivers of the repository under check, defused for the
    // reads that hash or convert the working tree (#911): a
    // .gitattributes `filter=x` plus a filter.x.clean/smudge/process of
    // the config (or a file it includes) would run when git hashes a
    // stat-dirty or intent-to-add file. The names are read once per
    // public entry point — every guarded call below shares the one list —
    // and each becomes the `-c` pairs of NeutralizingConfigArguments. A
    // read that fails fails the gate's read itself, the same
    // AffectedException a failing git call throws: never a silent skip,
    // which would let the guarded call run un-defused. The git of the
    // read is the bounded runner's own (the ownership check on the
    // resolved path): no git path is resolved here.
    private static async Task<IReadOnlyList<string>> NeutralizeFilterDriversAsync(
        string repositoryRoot,
        CancellationToken ct)
    {
        try
        {
            return await GitFilterDrivers.NeutralizingArgumentsAsync(repositoryRoot, gitDirectory: null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            throw new AffectedException($"git config --null --get-regexp ^filter\\. failed: {ex.Message}", ex);
        }
    }

    // `-c <setting>` for every filter-driver setting, ahead of the
    // subcommand they must precede: a command-line `-c` wins over every
    // config file. The pairs do reach git's children (a submodule status
    // child) through GIT_CONFIG_PARAMETERS, but they name only the
    // superproject's drivers — a submodule's drivers live in the
    // submodule's own config, which the read never sees. What keeps a
    // submodule's filters from running is --ignore-submodules=dirty on
    // the diffs: no submodule status child ever starts.
    private static IEnumerable<string> NeutralizingConfigArguments(IReadOnlyList<string> settings)
    {
        foreach (string setting in settings)
        {
            yield return "-c";
            yield return setting;
        }
    }

    private static void ThrowIfGitFailed(GitCommandResult result, string stepLabel, string suffix)
    {
        if (result.ExitCode is 0)
        {
            return;
        }

        throw new AffectedException(
            string.Create(CultureInfo.InvariantCulture, $"{stepLabel} failed (exit {result.ExitCode}): {FormatStderr(result.StandardError)}{suffix}"));
    }

    // One git through the bounded runner (BoundedGit): the full path from
    // GitExecutable, the gate's environment, the pinned locale, a closed
    // stdin, both pipes pumped under a cap and one deadline, and the whole
    // process tree killed on a cancellation or a breach - with a bounded
    // wait for the exit, so the temp index cleanup that follows does not
    // race a git still writing. The exit code is the caller's to judge;
    // a refused run (git not found or not started, a breach) is an
    // AffectedException, as before. The temporary index is required, as it
    // is of RunGitAsync: null for a call on the repository's own index, the
    // copy for a call on a temporary one - every caller states which, so no
    // call picks one by a default (#1229).
    private static async Task<GitCommandResult> ExecuteGitAsync(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        TempIndex? tempIndex,
        CancellationToken ct)
    {
        // The strip in GitEnvironment.Apply removes an inherited
        // GIT_INDEX_FILE, GIT_OBJECT_DIRECTORY and
        // GIT_ALTERNATE_OBJECT_DIRECTORIES; the temp ones are therefore set
        // only afterwards (the runner applies the options' environment words
        // after the shared pass), so exactly the explicitly passed ones
        // survive: the index copy and the fresh objects directory outside
        // the repository, with the user's object database as the alternate.
        BoundedGit.GitRunOptions options = new(MaxOutputBytes, _deadline)
        {
            ExtraEnvironment = tempIndex is null ? [] : TempIndexEnvironment(tempIndex),
            ExtraConfig = tempIndex is null ? [] : TempIndexSettings(tempIndex),
        };

        try
        {
            BoundedGit.GitRun run = await BoundedGit.RunAsync(repositoryRoot, arguments, options, ct).ConfigureAwait(false);

            // The stderr of the run, as the report of it names it: the
            // run's own sanitised text (m6) - every control character,
            // backtick and backslash of git's own text escaped, so the
            // repository cannot forge a line of the report - and the
            // runner's note behind it, when the runner kept only a part
            // of what git wrote.
            return new GitCommandResult(run.ExitCode, DecodeLeniently(run.Output), run.SanitisedError);
        }
        catch (GitReadException ex)
        {
            throw new AffectedException(ex.Message, ex);
        }
    }

    // The text of the run's stdout, the way the redirected
    // StandardOutput reader read it before the runner: UTF-8 with a
    // replacement for the bytes that are not UTF-8, and a byte order
    // mark consumed. Git answers in UTF-8 - the paths and the hashes
    // of the calls above - so the mark of another encoding is no part
    // of an answer of this gate.
    private static string DecodeLeniently(ReadOnlyMemory<byte> bytes)
    {
        ReadOnlySpan<byte> body = bytes.Span;
        if (body.Length >= 3 && body[0] is 0xEF && body[1] is 0xBB && body[2] is 0xBF)
        {
            return Encoding.UTF8.GetString(body[3..]);
        }

        return Encoding.UTF8.GetString(body);
    }

    private sealed record GitCommandResult(int ExitCode, string StandardOutput, string StandardError);

    // What every call on the temp index carries besides its arguments, set
    // here so no such call can miss one:
    // - GIT_INDEX_FILE: the copy, so every index write (add -N, or a diff
    //   that refreshes the index it was given) lands on it alone.
    // - GIT_OBJECT_DIRECTORY with GIT_ALTERNATE_OBJECT_DIRECTORIES: the
    //   fresh empty directory, and the user's object database as the
    //   alternate everything existing is still read through (git follows
    //   the user's own info/alternates as well). New objects — the empty
    //   blob an add -N records — go to the fresh directory, never into
    //   the user's repository.
    // - core.splitIndex=false: with the user's core.splitIndex=true a write
    //   to the copy (add -N, or a diff that refreshes the index it was
    //   given) would also write a new .git/sharedindex.* into the user's
    //   repository; disabled, every write lands on the copy alone. Reading
    //   the copy still goes through the user's shared index when the copy
    //   came from a split-index repository, which touches that file's
    //   mtime — no new file and no content change, the same as any
    //   git status.
    // - index.sparse=false: with a sparse index (cone mode, sparse-checkout
    //   --sparse-index, Scalar) an add -N under a sparse-directory entry
    //   crashes git; held as a full index the copy takes the add. Only the
    //   copy changes form (#766).
    // - core.hooksPath: the empty directory made for this call. The user's
    //   post-index-change hook runs on every index write git makes, the
    //   copy's included; pointed here, git finds no hook and runs none.
    // - core.fsmonitor=false: git would otherwise start the user's
    //   fsmonitor daemon (it writes .git/fsmonitor--daemon* into the
    //   repository) or run its watchman hook.
    // - core.untrackedCache=false: ls-files --others would otherwise write
    //   an untracked cache into the copy, or consult the one the user's
    //   index carries.
    // - GIT_NO_LAZY_FETCH=1: in a partial clone, a `diff -M` that needs a
    //   base blob missing from the local object database would start a
    //   lazy fetch — network, core.sshCommand, credential helpers.
    //   Refused instead: the call fails and surfaces as
    //   AffectedException, fail-closed. The shared environment of the run
    //   sets the word already (and the allowlist of the runner has no
    //   word of it: a caller may not bring the lazy fetch back).
    private static IReadOnlyList<KeyValuePair<string, string>> TempIndexEnvironment(TempIndex tempIndex)
    {
        return
        [
            new("GIT_INDEX_FILE", tempIndex.IndexPath),
            new("GIT_OBJECT_DIRECTORY", tempIndex.ObjectsDirectory),
            new("GIT_ALTERNATE_OBJECT_DIRECTORIES", FormatAlternateObjectsEntry(tempIndex.RealObjectsDirectory)),
        ];
    }

    // The `-c` settings of the temp index, in the order the comment above
    // names them: a `-c` on the command line wins over every config file,
    // and a pair of this call - behind the runner's shared list - wins
    // over a key both name (core.hooksPath is such a key: the empty
    // directory of this call, not the git executable of the shared list).
    private static IReadOnlyList<KeyValuePair<string, string>> TempIndexSettings(TempIndex tempIndex)
    {
        return
        [
            new("core.splitIndex", "false"),
            new("index.sparse", "false"),
            new("core.hooksPath", tempIndex.HooksDirectory),
            new("core.fsmonitor", "false"),
            new("core.untrackedCache", "false"),
        ];
    }

    // Git splits GIT_ALTERNATE_OBJECT_DIRECTORIES on the platform path
    // separator (Path.PathSeparator) and unquotes an entry that starts
    // with `"` C-style, so a real objects path that contains the
    // separator or starts with `"` would be read as two entries or as a
    // different, dequoted path. Such a path is passed C-quoted: wrapped
    // in `"`, with `\` and `"` backslash-escaped, which git unquotes
    // back into the one path it is. Every other path goes in as itself.
    private static string FormatAlternateObjectsEntry(string objectsDirectory)
    {
        if (!objectsDirectory.Contains(Path.PathSeparator, StringComparison.Ordinal)
            && !objectsDirectory.StartsWith('"', StringComparison.Ordinal))
        {
            return objectsDirectory;
        }

        return "\"" + objectsDirectory
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static string FormatStderr(string stderrText)
    {
        string trimmed = stderrText.Trim();
        return string.IsNullOrEmpty(trimmed) ? "<empty>" : trimmed;
    }

    private static IEnumerable<string> SplitNullSeparated(string output)
    {
        if (string.IsNullOrEmpty(output))
        {
            yield break;
        }

        foreach (string part in output.Split('\0'))
        {
            if (!string.IsNullOrEmpty(part))
            {
                yield return part;
            }
        }
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/');

    // Parses `git diff -U0 --no-color` output, with renames either split
    // (--no-renames) or detected (-M). State machine, because
    // hunk body lines can mimic every header: a removed line "-- x" prints as
    // "--- x", an added line "++ x" prints as "+++ x". A header is therefore only
    // recognised outside a hunk, and the +++ header only after a --- header, which
    // is git's own order.
    // The second element of the result is the rename map: for every diff
    // entry that git reports as a rename (one with `rename from`/`rename to`
    // headers), the head path git named (normalised like ChangedLines keys)
    // maps to the raw base path git printed. Added, deleted and modified
    // files have no entry. Callers that do not care about the base path
    // discard it. An entry git diffs as a gitlink (mode 160000) is
    // flagged ChangedFileLines.IsGitlink, so a caller can tell a submodule
    // the diff moved — whose files never appear in it — from a file's own
    // line ranges.
    private static (Dictionary<string, ChangedFileLines> Files, IReadOnlyDictionary<string, string> Renames) ParseUnifiedDiff(string diffOutput)
    {
        Dictionary<string, ChangedFileLines> files = [with(StringComparer.Ordinal)];
        Dictionary<string, string> renames = [with(StringComparer.Ordinal)];
        if (string.IsNullOrEmpty(diffOutput))
        {
            return (files, renames);
        }

        FileDiffState state = new();
        foreach (string line in SplitLines(diffOutput))
        {
            ParseDiffLine(files, renames, state, line);
        }

        AddFileDiff(files, renames, state);
        return (files, renames);
    }

    private sealed class FileDiffState
    {
        public string? OldPath;
        public string? NewPath;
        public bool WholeFile;
        public bool IsGitlink;
        public List<ChangedLineRange> Ranges = [];
        public List<int> Deletions = [];
        public bool ExpectNewHeader;
        public bool InHunk;
        public bool IsRename;
    }

    private static void ParseDiffLine(Dictionary<string, ChangedFileLines> files, Dictionary<string, string> renames, FileDiffState state, string line)
    {
        if (line.StartsWith("diff --git ", StringComparison.Ordinal))
        {
            AddFileDiff(files, renames, state);
            state.OldPath = null;
            state.NewPath = null;
            state.WholeFile = false;
            state.IsGitlink = false;
            state.Ranges = [];
            state.Deletions = [];
            state.ExpectNewHeader = false;
            state.InHunk = false;
            state.IsRename = false;
            return;
        }

        if (state.InHunk)
        {
            ParseHunkBodyLine(state, line);
            return;
        }

        if (line.StartsWith("--- ", StringComparison.Ordinal))
        {
            ParseOldPathHeader(state, line);
            return;
        }

        if (state.ExpectNewHeader && line.StartsWith("+++ ", StringComparison.Ordinal))
        {
            ParseNewPathHeader(state, line);
            return;
        }

        if (line.StartsWith("rename from ", StringComparison.Ordinal))
        {
            state.OldPath = ParseRenameFromPath(line);
            state.IsRename = true;
            return;
        }

        if (line.StartsWith("rename to ", StringComparison.Ordinal))
        {
            state.NewPath = ParseRenameToPath(line);
            return;
        }

        if (IsGitlinkHeader(line))
        {
            state.IsGitlink = true;
            return;
        }

        TryStartHunk(state, line);
    }

    // The `--- a/<path>` (or `--- /dev/null`) header: the diff's base side.
    // A /dev/null base marks a whole new head file.
    private static void ParseOldPathHeader(FileDiffState state, string line)
    {
        state.OldPath = ParseDiffPath(line["--- ".Length..], "a/", out bool isDevNull);
        state.WholeFile = isDevNull;
        state.ExpectNewHeader = true;
    }

    // The `+++ b/<path>` (or `+++ /dev/null`) header, recognised only after
    // its `---` pair: the diff's head side. A /dev/null head side marks a
    // deleted file: no head side exists, so no head ranges; the old path
    // still counts as changed.
    private static void ParseNewPathHeader(FileDiffState state, string line)
    {
        state.ExpectNewHeader = false;
        string path = ParseDiffPath(line["+++ ".Length..], "b/", out bool isDevNull);
        if (isDevNull)
        {
            state.NewPath = state.OldPath;
            state.Ranges = [];
            return;
        }

        state.NewPath = path;
    }

    private static void ParseHunkBodyLine(FileDiffState state, string line)
    {
        if (line.StartsWith("@@ -", StringComparison.Ordinal))
        {
            state.InHunk = false;
            TryStartHunk(state, line);
            return;
        }

        if (line.Length is 0 || line[0] is '-' or '+' or '\\')
        {
            return;
        }

        state.InHunk = false;
    }

    private static void TryStartHunk(FileDiffState state, string line)
    {
        if (state.NewPath is null
            || !TryParseHunkHeader(line, out int start, out int count))
        {
            return;
        }

        // Always enter the hunk, even when the new-side count is 0: a
        // pure-deletion hunk still has `-removed` body lines to walk over,
        // and one of them can be a removed line that starts with `--- ` or
        // `+++ `, which ParseDiffLine would misread as a path header. The
        // hunk-body branch ignores those prefixes.
        state.InHunk = true;
        if (count is 0)
        {
            state.Deletions.Add(start);
            return;
        }

        state.Ranges.Add(new ChangedLineRange(start, start + count - 1));
    }

    // The diff lines that carry mode 160000, git's gitlink (a submodule):
    // the `index <old>..<new> 160000` line of a submodule moved to another
    // commit, and the `new file mode 160000` / `deleted file mode 160000`
    // lines of an added or removed one. A regular file is 100644/100755 and
    // a symlink 120000, so the mode alone tells a gitlink from every file.
    // The diff then holds only the gitlink — one hunk of submodule commits
    // — and no path of a file inside it.
    private static bool IsGitlinkHeader(string line)
    {
        return (line.StartsWith("index ", StringComparison.Ordinal) && line.EndsWith(" 160000", StringComparison.Ordinal))
            || line is "new file mode 160000" or "deleted file mode 160000";
    }

    private static void AddFileDiff(Dictionary<string, ChangedFileLines> files, Dictionary<string, string> renames, FileDiffState state)
    {
        if (state.NewPath is null)
        {
            return;
        }

        files[state.NewPath] = new ChangedFileLines(state.WholeFile, [.. state.Ranges])
        {
            Deletions = [.. state.Deletions],
            IsGitlink = state.IsGitlink,
        };

        if (!state.IsRename || state.OldPath is null)
        {
            return;
        }

        // The key is the normalised head path, the value the raw base
        // path git printed (no '/'-normalisation: a Linux/macOS file
        // named `a\b.cs` is its own path there, and git cat-file needs
        // the raw form). ChangedLines keys are normalised too, so the two
        // meet under the same key.
        renames[NormalizePath(state.NewPath)] = state.OldPath;
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        foreach (string part in text.Split('\n'))
        {
            yield return part.TrimEnd('\r');
        }
    }

    // The `rename to <path>` header (printed only when renames are detected)
    // names the head path of a renamed file directly, without the b/ prefix
    // the +++ header carries; a quoted path decodes as in ParseDiffPath. A
    // pure rename has no ---/+++ pair and no hunks, so this line alone puts
    // it in the result, under its new path; a rename with edits later gets
    // the same path again from the +++ header.
    private static string ParseRenameToPath(string line)
    {
        string path = line["rename to ".Length..];
        return path.StartsWith('"', StringComparison.Ordinal) ? UnquoteDiffPath(path) : path;
    }

    // The `rename from <path>` header is the rename's base side: it names
    // the path the file had at the base ref, unquoted the same way
    // ParseRenameToPath unquotes `rename to`. Pure renames have no ---/+++
    // pair, so this header is the only line that carries the base path; a
    // rename with edits also gets `--- a/<old>` later, and both set
    // state.OldPath to the same path.
    private static string ParseRenameFromPath(string line)
    {
        string path = line["rename from ".Length..];
        return path.StartsWith('"', StringComparison.Ordinal) ? UnquoteDiffPath(path) : path;
    }

    // The prefixes are forced by the diff invocation (`--src-prefix=a/
    // --dst-prefix=b/`), so stripping is always right: strip `a/` only from the
    // --- path and `b/` only from the +++ path. A file literally named
    // "a/..." or "b/..." on the wrong side keeps its name. Git appends one
    // TAB after a path that contains a space (after the closing quote when
    // the path is quoted), so that TAB is cut before unquoting; no other tab
    // can be left, because git quotes any path that contains one. The TAB is
    // appended to /dev/null too, when the path on the other side contains a
    // space (`--- a/x y.cs<TAB>` / `+++ /dev/null<TAB>`): the cut runs
    // before the /dev/null check, so that case is covered.
    private static string ParseDiffPath(string headerText, string prefix, out bool isDevNull)
    {
        isDevNull = false;
        string path = headerText;
        if (path.EndsWith('\t', StringComparison.Ordinal))
        {
            path = path[..^1];
        }

        if (path.StartsWith('"', StringComparison.Ordinal))
        {
            path = UnquoteDiffPath(path);
        }

        if (path is "/dev/null")
        {
            isDevNull = true;
            return string.Empty;
        }

        if (path.Length > prefix.Length && path.StartsWith(prefix, StringComparison.Ordinal))
        {
            path = path[prefix.Length..];
        }

        return path;
    }

    // Decodes git's C-style quoting completely: the simple escapes (\", \\,
    // \n, \t, \r, \a, \b, \f, \v) and the three-digit octal escapes. The octal
    // escapes are raw bytes, so the unquoted text is collected as bytes and
    // decoded as UTF-8 ("\303\251.cs" becomes "é.cs"). Git still quotes paths
    // with control characters, " or \, and quoted paths can carry raw
    // multi-byte characters, so literal runs are encoded as whole runs.
    // internal for the small tests (SYT-COMPLEX, #1317)
    internal static string UnquoteDiffPath(string quoted)
    {
        if (quoted.Length < 2 || quoted[0] is not '"' || !quoted.EndsWith('"', StringComparison.Ordinal))
        {
            return quoted.TrimStart('"');
        }

        int closing = quoted.Length - 1;
        List<byte> bytes = [with(quoted.Length - 2)];
        int literalStart = 1;
        for (int i = 1; i < closing; i++)
        {
            if (quoted[i] is not '\\')
            {
                continue;
            }

            if (i > literalStart)
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(quoted[literalStart..i]));
            }

            i++;
            if ((i + 2 <= closing - 1)
                && IsOctalDigit(quoted[i]) && IsOctalDigit(quoted[i + 1]) && IsOctalDigit(quoted[i + 2]))
            {
                bytes.Add((byte)(((quoted[i] - '0') * 64) + ((quoted[i + 1] - '0') * 8) + (quoted[i + 2] - '0')));
                i += 2;
                literalStart = i + 1;
                continue;
            }

            if (i >= closing)
            {
                // A backslash right before the closing quote is not git
                // quoting; drop it.
                literalStart = closing;
                break;
            }

            bytes.Add(quoted[i] switch
            {
                'n' => (byte)'\n',
                'r' => (byte)'\r',
                't' => (byte)'\t',
                'a' => (byte)'\a',
                'b' => (byte)'\b',
                'f' => (byte)'\f',
                'v' => (byte)'\v',
                var other => (byte)other,
            });
            literalStart = i + 1;
        }

        if (literalStart < closing)
        {
            bytes.AddRange(Encoding.UTF8.GetBytes(quoted[literalStart..closing]));
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    private static bool IsOctalDigit(char c) => c is >= '0' and <= '7';

    // `@@ -a[,b] +c[,d] @@ ...`: the head side is c (start) and d (count); a
    // missing `,d` means 1, and d = 0 is a pure deletion with no head lines.
    private static bool TryParseHunkHeader(string line, out int start, out int count)
    {
        start = 0;
        count = 1;
        if (!line.StartsWith("@@ -", StringComparison.Ordinal))
        {
            return false;
        }

        int headIndex = line.IndexOf(" +", 4, StringComparison.Ordinal);
        if (headIndex < 0)
        {
            return false;
        }

        int end = line.IndexOf(" @@", headIndex + 2, StringComparison.Ordinal);
        ReadOnlySpan<char> head = end < 0
            ? line.AsSpan(headIndex + 2)
            : line.AsSpan(headIndex + 2, end - headIndex - 2);
        int comma = head.IndexOf(',');
        ReadOnlySpan<char> startText = comma < 0 ? head : head[..comma];
        if (!TryParseDigits(startText, out start))
        {
            return false;
        }

        return comma < 0 || TryParseDigits(head[(comma + 1)..], out count);
    }

    private static bool TryParseDigits(ReadOnlySpan<char> text, out int value)
    {
        value = 0;
        if (text.IsEmpty)
        {
            return false;
        }

        foreach (char c in text)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
