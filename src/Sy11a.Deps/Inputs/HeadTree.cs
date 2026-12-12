using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Deps.Inputs;

// The head's tree listing as the paths the gate looks for (case 0011
// R-062, plan ruling "Target frameworks without a build"): every read
// walks the listing git already answered, never the disk - the head
// is the objects, and a work tree may say something else. The paths
// are the tree's own, `/`-separated and repository-relative, and an
// entry of any type counts where a path is looked for: whether it may
// be read is `GitObjects`' word, and a link or gitlink where a build
// file or a project is expected is the read's refusal, not this
// index's silence.
internal sealed class HeadTree
{
    private const string PropsName = "Directory.Build.props";

    private const string TargetsName = "Directory.Build.targets";

    private const string RspName = "Directory.Build.rsp";

    private const string PackagesName = "Directory.Packages.props";

    private const string ObjDirectoryName = "obj";

    private const string UserSuffix = ".user";

    private readonly Dictionary<string, GitTreeEntry> _entries = [with(StringComparer.Ordinal)];

    // Every tracked build file — any case of the four names — indexed
    // under its directory, compared ignoring case: built once with the
    // listing and looked up once per directory of each project's walk
    // (O(depth) per project, no scan of every file per project; review
    // 1.4-r13, item 2). Each list holds its files in path order.
    private readonly Dictionary<string, List<BuildFile>> _buildFilesByDirectory = [with(StringComparer.OrdinalIgnoreCase)];

    // Every tracked path indexed under its directory, compared
    // ordinally, each list in path order ignoring case — the order the
    // prefix walks below binary-search over, for the per-project
    // patterns (`obj/` extensions imports, `<project>.user`) match the
    // names ignoring case — so one project reads one directory's list
    // at the run of its prefix alone, not every path the tree carries
    // (review 1.4-r14, item 7).
    private readonly Dictionary<string, List<string>> _pathsByDirectory = [with(StringComparer.Ordinal)];

    // Every tracked path directly under a directory whose own last
    // segment is `obj` in any case, indexed under its directory
    // compared ignoring case: the spellings of one directory — `obj`,
    // `OBJ`, `Src/App/obj` — share one bucket, and each path's own
    // spelling says whether it is the exact `obj/` or another case of
    // it (review 1.4, item 3).
    private readonly Dictionary<string, List<string>> _objPathsByDirectory = [with(StringComparer.OrdinalIgnoreCase)];

    // The obj buckets that hold their files under more than one
    // spelling of their directory, keyed as the index above: marked
    // by one pass when the index is built, so the per-project
    // question below compares each file's spelling with the
    // project's exact one only for these, and a bucket of one
    // spelling answers from that spelling alone (review 1.4-r15,
    // item 2).
    private readonly HashSet<string> _objBucketsWithVariants = [with(StringComparer.OrdinalIgnoreCase)];

    public HeadTree(IReadOnlyList<GitTreeEntry> entries)
    {
        foreach (GitTreeEntry entry in entries)
        {
            // A tree cannot carry one path twice; the belt keeps the
            // last, as a listing of a broken git would print it.
            _entries[entry.Path] = entry;
            AddBuildFile(entry.Path);
            AddPath(entry.Path);
            AddObjPath(entry.Path);
        }

        foreach (List<BuildFile> files in _buildFilesByDirectory.Values)
        {
            files.Sort(static (left, right)
                => string.CompareOrdinal(left.Path, right.Path));
        }

        foreach (List<string> paths in _pathsByDirectory.Values)
        {
            paths.Sort(StringComparer.OrdinalIgnoreCase);
        }

        foreach ((string directory, List<string> paths) in _objPathsByDirectory)
        {
            paths.Sort(StringComparer.OrdinalIgnoreCase);
            if (ObjSpellingsDiffer(paths))
            {
                _objBucketsWithVariants.Add(directory);
            }
        }
    }

    public GitTreeEntry? Entry(string path)
        => _entries.TryGetValue(path, out GitTreeEntry? entry) ? entry : null;

    // Whether a path the solutions check names is a blob of the tree:
    // a solution may list a directory or a gitlink under a project's
    // name, and neither is a project the gate can read.
    public bool HasBlob(string path)
        => Entry(path)?.Type is GitTreeEntryType.Blob;

    // Every tracked project (plan ruling "Which projects SYV0022
    // reads"), in path order: a project outside every solution still
    // has its target frameworks checked. The extensions match
    // ignoring case, for MSBuild opens a tracked `A.CSPROJ` as
    // readily as `a.csproj`.
    public IReadOnlyList<string> Projects()
    {
        return PathsOf(static entry => entry.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || entry.Path.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
            || entry.Path.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase));
    }

    // Every gitlink of the tree (review 1.4, item 9), in path order:
    // a submodule's contents live in another repository's tree, so
    // the listing carries the path and nothing under it — the caller
    // lists each as one not-checked line, for a `ProjectReference`
    // into a submodule builds a framework the gate never read.
    public IReadOnlyList<string> Gitlinks()
        => PathsOf(static entry => entry.Type is GitTreeEntryType.Commit);

    // Every tracked solution of the ruling, `.sln` and `.slnx` — a
    // `.slnf` filters a solution and adds no project, so it is not
    // read — in path order, the extensions matched ignoring case as
    // the solution loaders accept them.
    public IReadOnlyList<string> Solutions()
    {
        return PathsOf(static entry => entry.Path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || entry.Path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase));
    }

    // Every tracked solution-level build file (issue #993, R-e of the
    // ruling 2026-10-30): a `Directory.Solution.props` or
    // `Directory.Solution.targets`, or a `before.*.sln.targets` or
    // `after.*.sln.targets`, ANYWHERE in the tree — a solution build
    // imports them around every project of the solution wherever they
    // sit, and the gate reads none of them, so a tree that carries one
    // refuses whole. The names match ignoring case, for a
    // case-insensitive checkout imports a mis-cased twin as readily
    // (fail closed); in path order. Reading them is a later
    // improvement, not this one.
    public IReadOnlyList<string> SolutionLevelFiles()
        => PathsOf(static entry => IsSolutionLevelFile(FileName(entry.Path)));

    private static bool IsSolutionLevelFile(string name)
    {
        return name.Equals("Directory.Solution.props", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Directory.Solution.targets", StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith("before.", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".sln.targets", StringComparison.OrdinalIgnoreCase))
            || (name.StartsWith("after.", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".sln.targets", StringComparison.OrdinalIgnoreCase));
    }

    // The nearest `Directory.Build.props` of one project: the first
    // walking up the project's directories in the listing, up to the
    // root — the one MSBuild imports itself. Null when no ancestor
    // directory carries one: the project stands alone.
    public string? NearestProps(string projectPath)
    {
        foreach (string directory in DirectoriesOf(projectPath))
        {
            if (PresentAt(directory, PropsName) is { } present)
            {
                return present;
            }
        }

        return null;
    }

    // The tracked build file a chain import at `ofPath` pulls in (issue
    // #966): the documented idiom's `'$(MSBuildThisFileDirectory)../'`
    // starts the search one directory above the importing file's own,
    // so this walks the same `DirectoriesOf` chain from the importing
    // file's parent directory and answers the first tracked path named
    // exactly `fileName` (ordinal) — a near-miss case spelling is
    // `BuildFilesInAnotherCase`'s refusal, not this walk's match. Null
    // when no ancestor directory above carries one.
    internal string? NextAncestorOf(string fileName, string ofPath)
    {
        foreach (string directory in DirectoriesOf(ofPath).Skip(1))
        {
            if (PresentAt(directory, fileName) is { } present)
            {
                return present;
            }
        }

        return null;
    }

    // The tracked blob a recognized literal import's relative rest
    // resolves to (issue #971): the rest is joined to the importing
    // file's own directory — a bare relative import resolves there, and
    // the `$(MSBuildThisFileDirectory)` token of the recognizer's other
    // form means it — the path is resolved the one way the repository
    // holds it (`RepositoryPath.Resolve`: the empty and `.` segments
    // dropped, the `..` segments popping one each), and a walk that
    // stays inside the repository answers the path it reaches when the
    // tree carries it as a blob. Null when a `..` pops past the root —
    // outside the repository — or when the path reached is no tracked
    // blob: untracked or missing, and the caller refuses the import
    // naming the path it named.
    internal string? ResolvedBlobOf(string rest, string ofPath)
    {
        string directory = DirectoryOf(ofPath);
        string combined = directory.Length is 0 ? rest : directory + "/" + rest;
        string? resolved = RepositoryPath.Resolve(combined);
        return resolved is not null && HasBlob(resolved) ? resolved : null;
    }

    // Every file MSBuild evaluates around a project that no `Import`
    // of the two files the gate reads names (plan ruling "Target
    // frameworks without a build", review)): the
    // `Directory.Build.rsp` of the project's directory and its
    // ancestors, nearest first — the rsp may pass `-p:TargetFramework`,
    // so each one may decide the value whatever its distance — the
    // NEAREST ancestor's `Directory.Build.targets` alone (review r45,
    // m1: MSBuild imports only the nearest one, farther ancestors'
    // only through the nearest's own chain-up import, so their text is
    // no part of the evaluation and ranking it would let an unimported
    // farther literal decide over the nearer definition the build
    // really keeps), plus the nearest `Directory.Packages.props` and
    // the project's own extensions files and user file
    // (`ExtensionFiles` below), which MSBuild imports the same way.
    // Each is checked by the caller: a file that parses by the
    // narrowed mention rule — target framework text in a position
    // MSBuild evaluates (`MsBuildDocument.MentionsTargetFramework`,
    // issue #971) — and a response file, whose lines are not XML, by
    // its whole text.
    public IReadOnlyList<string> EvaluatedFiles(string projectPath)
    {
        List<string> files = [];
        string? packages = null;
        string? targets = null;
        foreach (string directory in DirectoriesOf(projectPath))
        {
            targets ??= PresentAt(directory, TargetsName);
            AddPresent(files, directory, RspName);
            packages ??= PresentAt(directory, PackagesName);
        }

        // The ranked files in MSBuild's own import order (review 1059,
        // D1): the extension files first — the obj extension props are
        // imported at Microsoft.Common.props:74 and the obj extension
        // targets at Microsoft.Common.targets:42 — then the nearest
        // `Directory.Packages.props` (NuGet.props imports it at :127,
        // after the obj props), then the nearest
        // `Directory.Build.targets`, which Microsoft.Common.targets
        // imports LAST (:60) and whose definitions — and its imports'
        // — therefore win the evaluation. The name lookup ranks the
        // files of one side by this list order, so the extension
        // targets stand before the nearest targets and the obj props
        // before the packages file.
        files.AddRange(ExtensionFiles(projectPath));
        if (packages is not null)
        {
            files.Add(packages);
        }

        if (targets is not null)
        {
            files.Add(targets);
        }

        return files;
    }

    // The exact path of one build-file name under one directory when
    // the tree carries it, else null.
    private string? PresentAt(string directory, string name)
    {
        string candidate = At(directory, name);
        return _entries.ContainsKey(candidate) ? candidate : null;
    }

    private void AddPresent(List<string> files, string directory, string name)
    {
        if (PresentAt(directory, name) is not { } present)
        {
            return;
        }

        files.Add(present);
    }

    // The tracked files the project's own file name decides (review
    // ruling 2026-10-27): every `<project>.*.props` and
    // `<project>.*.targets` of the project's own `obj/` directory — the
    // extensions imports Microsoft.Common.props and targets make at the
    // paths `MSBuildProjectExtensionsPath` names — and the
    // `<project>.user` beside the project, which Microsoft.Common.props
    // imports when it is there. The `obj/` walked is the project's own
    // standard one: what is refused is a definition of one of the
    // import-hook properties anywhere in the two files the resolver
    // reads — the project and its nearest props — and an `obj/`
    // directory spelled in another case (`ObjFilesInAnotherCase` below),
    // so the walk answers for the standard paths alone. The names match
    // ignoring case, for a case-insensitive checkout imports
    // `App.csproj.USER` as readily (fail closed); the project's own file
    // name is the tree's exact spelling, so only the parts around it
    // can vary.
    private IEnumerable<string> ExtensionFiles(string projectPath)
    {
        string directory = DirectoryOf(projectPath);
        string fileName = FileName(projectPath);
        foreach (string path in PathsStartingWith(At(directory, ObjDirectoryName), fileName))
        {
            if (HasExtensionName(FileName(path), fileName))
            {
                yield return path;
            }
        }

        foreach (string path in PathsStartingWith(directory, fileName))
        {
            if (HasUserName(FileName(path), fileName))
            {
                yield return path;
            }
        }
    }

    // The tracked paths of one directory whose file names start with the
    // project's own file name and a dot, ignoring case, in list order:
    // the per-directory list is sorted ignoring case, so the run — every
    // case of the prefix together — begins at the first path not before
    // the prefix, found by binary search, and ends where the prefix
    // stops matching; no walk of the directory's every path per project
    // (review 1.4-r14, item 7).
    private IEnumerable<string> PathsStartingWith(string directory, string fileName)
    {
        IReadOnlyList<string> paths = PathsIn(directory);
        string prefix = At(directory, fileName + ".");
        for (int at = LowerBound(paths, prefix); at < paths.Count; at++)
        {
            if (!FollowsFileName(FileName(paths[at]), fileName))
            {
                yield break;
            }

            yield return paths[at];
        }
    }

    // The first index of a list of paths none of which stands before the
    // prefix, both compared ignoring case — the lower bound the sorted
    // list binary-searches for.
    private static int LowerBound(IReadOnlyList<string> paths, string prefix)
    {
        int low = 0;
        int high = paths.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (string.Compare(paths[middle], prefix, StringComparison.OrdinalIgnoreCase) < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    // The tracked paths directly in one directory — no deeper — in
    // path order ignoring case, empty when the tree carries none.
    private IReadOnlyList<string> PathsIn(string directory)
        => _pathsByDirectory.TryGetValue(directory, out List<string>? paths) ? paths : [];

    // `<project>.<anything>.props` or `<project>.<anything>.targets`,
    // ignoring case: the name is the project's own file name followed by
    // a dot and ends in one of the two suffixes. A name one dot short —
    // `<project>.props` — matches too: over-reading a tracked `obj/`
    // file is one refusal, under-reading one is the hole the ruling
    // closes.
    private static bool HasExtensionName(string name, string projectFile)
    {
        return FollowsFileName(name, projectFile)
            && (name.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".targets", StringComparison.OrdinalIgnoreCase));
    }

    // `<project>.user`, ignoring case: the project's own file name, a
    // dot, and the user suffix, nothing between.
    private static bool HasUserName(string name, string projectFile)
    {
        return name.Length == projectFile.Length + UserSuffix.Length
            && FollowsFileName(name, projectFile)
            && string.Equals(name[(projectFile.Length + 1)..], "user", StringComparison.OrdinalIgnoreCase);
    }

    // The name starts with the project's own file name and a dot is the
    // next character, compared ignoring case.
    private static bool FollowsFileName(string name, string projectFile)
    {
        return name.Length > projectFile.Length
            && string.Compare(name, 0, projectFile, 0, projectFile.Length, StringComparison.OrdinalIgnoreCase) is 0
            && name[projectFile.Length] is '.';
    }

    // The build files of another case that one project's directories
    // carry: on a case-insensitive file system MSBuild imports
    // `directory.build.props` in any case of the four names, and a
    // directory whose segments differ in case only — `SRC` for `src`
    // — checks out as one directory with the project's own, so the
    // props it holds is imported there too, while the gate reads the
    // exact spellings ordinally and would silently miss both. Every
    // tracked build file whose directory equals the project's
    // directory or an ancestor of it ignoring case but not exactly,
    // or whose name is another case of the exact name, is therefore
    // one problem for the project (fail closed, the
    // parser-differential family of the case-insensitive extensions
    // above), naming the tracked file and the exact spelling to
    // rename it to. Nearest directory first, path order within one.
    public IReadOnlyList<(string Path, string RenameTo)> BuildFilesInAnotherCase(string projectPath)
    {
        List<(string Path, string RenameTo)> carried = [];
        foreach (string directory in DirectoriesOf(projectPath))
        {
            if (!_buildFilesByDirectory.TryGetValue(directory, out List<BuildFile>? files))
            {
                continue;
            }

            foreach (BuildFile file in files)
            {
                string? renameTo = RenameTo(file, directory);
                if (renameTo is not null)
                {
                    carried.Add((file.Path, renameTo));
                }
            }
        }

        return carried;
    }

    // The exact spelling one indexed build file must be renamed to,
    // when its directory or its name differs in case from the
    // spellings the gate reads: the exact path when the directory
    // differs — the project's own ancestor spelling carries the exact
    // name — and the exact name alone when only the name differs.
    // Null when both match exactly: that is the file the gate reads.
    private static string? RenameTo(BuildFile file, string directory)
    {
        if (!string.Equals(file.Directory, directory, StringComparison.Ordinal))
        {
            return At(directory, file.ExactName);
        }

        return string.Equals(file.Name, file.ExactName, StringComparison.Ordinal)
            ? null
            : file.ExactName;
    }

    // The tracked files of the obj/ directory in another case that one
    // project's own directory carries (review 1.4, item 3): on a
    // case-insensitive file system MSBuild's literal `obj/` import
    // resolves to `OBJ` — or to an `obj/` under a directory spelled in
    // another case — as readily as to `obj/`, while the gate reads the
    // exact spelling only, the mirror of `BuildFilesInAnotherCase` for
    // the extensions imports. Every tracked file directly under a
    // directory that equals the project's own `obj/` path ignoring case
    // but not exactly is one problem for the project, naming the file
    // and the exact path to rename it to; the files of the exact
    // `obj/` itself are read as ever and are not reported. In path
    // order ignoring case. Whether a bucket mixes spellings is
    // computed once when the index is built (`_objBucketsWithVariants`
    // above, review 1.4-r15, item 2): a bucket of one spelling answers
    // without a walk — nothing carried when that spelling is the exact
    // one, every file when the project's own path spells the directory
    // differently — and only a bucket that mixes them is walked per
    // project.
    public IReadOnlyList<(string Path, string RenameTo)> ObjFilesInAnotherCase(string projectPath)
    {
        string exact = At(DirectoryOf(projectPath), ObjDirectoryName);
        if (!_objPathsByDirectory.TryGetValue(exact, out List<string>? files))
        {
            return [];
        }

        if (_objBucketsWithVariants.Contains(exact))
        {
            List<(string Path, string RenameTo)> carried = [];
            foreach (string file in files)
            {
                if (!string.Equals(DirectoryOf(file), exact, StringComparison.Ordinal))
                {
                    carried.Add((file, At(exact, FileName(file))));
                }
            }

            return carried;
        }

        // One spelling carries the whole bucket, so every file's
        // directory is that one: nothing is carried when it is the
        // exact spelling, and every file is — renamed under the exact
        // directory — when the project's own path spells the directory
        // differently.
        if (string.Equals(DirectoryOf(files[0]), exact, StringComparison.Ordinal))
        {
            return [];
        }

        return [.. files.Select(file => (file, At(exact, FileName(file))))];
    }

    // Whether one obj bucket holds its files under more than one
    // spelling of their directory: the spellings share the bucket by
    // design (the index above folds case), and only such a bucket
    // forces the per-project question above to compare each file's
    // own spelling — one pass here at construction instead of one per
    // project (review 1.4-r15, item 2).
    private static bool ObjSpellingsDiffer(List<string> paths)
    {
        string spelling = DirectoryOf(paths[0]);
        foreach (string path in paths)
        {
            if (!string.Equals(DirectoryOf(path), spelling, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // A tracked path whose name is one of the four build files
    // ignoring case — the exact names included, for a mis-cased
    // directory matters whatever the name's case — indexed under its
    // directory for the per-project refusal above.
    private void AddBuildFile(string path)
    {
        string name = FileName(path);
        string? exactName = ExactNameOf(name);
        if (exactName is null)
        {
            return;
        }

        string directory = DirectoryOf(path);
        if (!_buildFilesByDirectory.TryGetValue(directory, out List<BuildFile>? files))
        {
            files = [];
            _buildFilesByDirectory.Add(directory, files);
        }

        files.Add(new BuildFile(path, directory, name, exactName));
    }

    // One tracked path in the per-directory index of every path.
    private void AddPath(string path)
    {
        string directory = DirectoryOf(path);
        if (!_pathsByDirectory.TryGetValue(directory, out List<string>? paths))
        {
            paths = [];
            _pathsByDirectory.Add(directory, paths);
        }

        paths.Add(path);
    }

    // One tracked path directly under an `obj/` directory of any case,
    // in the per-directory index of those alone.
    private void AddObjPath(string path)
    {
        string directory = DirectoryOf(path);
        if (!string.Equals(FileName(directory), ObjDirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!_objPathsByDirectory.TryGetValue(directory, out List<string>? paths))
        {
            paths = [];
            _objPathsByDirectory.Add(directory, paths);
        }

        paths.Add(path);
    }

    // The exact build-file name a file name equals ignoring case,
    // when it is one of the four; the names differ in more than
    // case, so at most one answers.
    private static string? ExactNameOf(string fileName)
    {
        if (string.Equals(fileName, PropsName, StringComparison.OrdinalIgnoreCase))
        {
            return PropsName;
        }

        if (string.Equals(fileName, TargetsName, StringComparison.OrdinalIgnoreCase))
        {
            return TargetsName;
        }

        if (string.Equals(fileName, PackagesName, StringComparison.OrdinalIgnoreCase))
        {
            return PackagesName;
        }

        return string.Equals(fileName, RspName, StringComparison.OrdinalIgnoreCase) ? RspName : null;
    }

    // The file name of one tree path: everything after the last `/`,
    // the whole path at the root. The one copy, shared with the head
    // walk (review 1.4, nit 7).
    internal static string FileName(string path)
    {
        int at = path.LastIndexOf('/', StringComparison.Ordinal);
        return at < 0 ? path : path[(at + 1)..];
    }

    // The directory of one tree path: everything before the last `/`,
    // the empty string at the root. Internal — not private — for the
    // cross-project write's exemption resolves its target's base the
    // same way (issue #993), the one copy shared like `FileName`.
    internal static string DirectoryOf(string path)
    {
        int at = path.LastIndexOf('/', StringComparison.Ordinal);
        return at < 0 ? string.Empty : path[..at];
    }

    // One file name under one directory of the tree, repository-
    // relative: the root's directory is the empty string, and its
    // files carry no leading `/`.
    private static string At(string directory, string name)
        => directory.Length is 0 ? name : directory + "/" + name;

    private IReadOnlyList<string> PathsOf(Func<GitTreeEntry, bool> hasTheKind)
    {
        List<string> paths = [.. _entries.Values.Where(hasTheKind).Select(static entry => entry.Path)];
        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    // The directories of one path, nearest first, the root last: the
    // project's own directory, then each ancestor, then the root's
    // empty name. A tree path is `/`-separated and never rooted, so
    // the walk is the segments before the last `/`.
    private static IEnumerable<string> DirectoriesOf(string path)
    {
        for (int at = path.LastIndexOf('/', StringComparison.Ordinal); at > 0; at = path.LastIndexOf('/', at - 1, StringComparison.Ordinal))
        {
            yield return path[..at];
        }

        yield return string.Empty;
    }

    // One tracked build file of any case of the four names: its own
    // path, directory and name as the tree spells them, and the exact
    // name it is a case of.
    private readonly record struct BuildFile(string Path, string Directory, string Name, string ExactName);
}
