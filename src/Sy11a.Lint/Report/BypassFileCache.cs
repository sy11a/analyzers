using Sy11a.Gate;

namespace Sy11a.Lint.Report;

internal sealed class BypassFileCache
{
    private static readonly StringComparer _pathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly HashSet<string> _excludedBuildFileDirectories =
        [with(_pathComparer), "node_modules", "packages", "artifacts", ".vs", "bin", "obj", ".git"];

    // Per M4 review 5 finding 6: .lean-worker is NOT a hard-coded static skip. The
    // build-files walk scans the filesystem (not the tracked-file list) and a consumer
    // could check a project or a Directory.Build.props under .lean-worker/ and add it
    // to their solution; the stop-gap would silently miss it. The skip is now decided
    // per run: under --self-policy we drop .lean-worker ONLY when no tracked file lies
    // under it (so the repository's own scratch dir never lands in the scan), and
    // outside --self-policy we walk past it entirely (consumer checkouts don't have
    // the directory at all). The cache already holds both the tracked list and the
    // self-policy flag.
    private const string LeanWorkerDirectoryName = ".lean-worker";

    // Files that are not build files (so the per-element scans in BuildFileScanner ignore
    // them) but still count as build / config files the gate should read line by line for
    // SY-BUILDPROP signals. Per M4 review 3 findings 5 and 11: .rsp is applied automatically
    // by the build and ignored by the gate (so its switches sail past every other check);
    // nuget.config is the only source of `globalPackagesFolder` and the only place a
    // SY-BUILDPROP needs to land. Any casing of these names is allowed (Linux is case-
    // sensitive; the case-insensitive match is for Windows / case-insensitive file
    // systems).
    private static readonly string[] _configFileNames =
    [
        "nuget.config",
        "Directory.Build.rsp",
    ];

    private readonly Dictionary<string, string[]> _lines = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, IReadOnlyList<(int Line, int Column)>> _pragmaHits = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, BuildFileIndex> _buildFileIndex = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, IReadOnlyList<BuildFileXmlScanner.XmlFinding>> _xmlFindings = [with(StringComparer.Ordinal)];
    private readonly ConfigFileSnapshot? _configFiles;
    private IReadOnlyList<string>? _buildFiles;
    // #1246 ruling 1: the in-repository files the compiled projects imported
    // (AddImportedBuildFiles), merged into GetBuildFiles. Keyed by the walk's
    // spelling so a file the walk finds too is listed once.
    private readonly HashSet<string> _importedBuildFiles = [with(_pathComparer)];

    // T2b: ImportAnchors' answer per project, by reference (the same
    // CompiledProject instance is handed to every fallback of a run; a
    // record's value equality would re-walk the whole import list).
    private readonly Dictionary<CompiledProject, IReadOnlyList<(string File, int Line, int Column)>> _importAnchors =
        [with(ReferenceEqualityComparer.Instance)];

    // Per issue #572: `configFiles` holds the lines decoded from the bytes the
    // scan-time trust check hashed. GetLines serves a path from it instead of
    // re-reading the file, so a file swapped after the hash read is never scanned
    // with unverified bytes. null (no snapshot) keeps the plain disk read.
    public BypassFileCache(string repositoryRoot, TrackedFiles trackedFiles, bool selfPolicy,
        ConfigFileSnapshot? configFiles = null)
    {
        RepositoryRoot = repositoryRoot;
        Tracked = trackedFiles;
        SelfPolicy = selfPolicy;
        _configFiles = configFiles;
    }

    public string RepositoryRoot { get; }
    public TrackedFiles Tracked { get; }
    public bool SelfPolicy { get; }
    internal int LineReads { get; private set; }

    public string[] GetLines(string path)
    {
        if (_lines.TryGetValue(path, out string[]? cached))
        {
            return cached;
        }

        // Per #572: the trust check already read these bytes and hashed them; serve
        // its lines rather than reading the file again (a second read could see a
        // swapped file). Only GetLines takes the snapshot: GetPragmaHits is called for
        // compile files, never for config files, so it reads the file itself.
        if (_configFiles is not null && _configFiles.TryGetLines(path, out string[]? snapshot))
        {
            _lines[path] = snapshot;
            return snapshot;
        }

        // #593: a path the snapshot does not hold still reads the disk here, while
        // RepositoryChecks treats a config file missing from the snapshot as unreadable. That is
        // harmless: ConfigFileScanTrustCheck has already raised SY-TRUST for such a file, so the
        // run fails on the trust problem whatever these lines say.
        string[] empty = [];
        try
        {
            string[] read = File.ReadAllLines(path);
            _lines[path] = read;
            return read;
        }
        catch (IOException)
        {
            _lines[path] = empty;
            return empty;
        }
        catch (UnauthorizedAccessException)
        {
            _lines[path] = empty;
            return empty;
        }
    }

    public IReadOnlyList<(int Line, int Column)> GetPragmaHits(string path)
    {
        if (_pragmaHits.TryGetValue(path, out IReadOnlyList<(int Line, int Column)>? cached))
        {
            return cached;
        }

        string[] empty = [];
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (IOException)
        {
            lines = empty;
        }
        catch (UnauthorizedAccessException)
        {
            lines = empty;
        }

        IReadOnlyList<(int Line, int Column)> result = PragmaScanner.ScanPragmas(path, lines);
        _pragmaHits[path] = result;
        return result;
    }

    public string? GetBuildFileLine(string path, int lineIndex)
    {
        string[] lines = GetLines(path);
        if (lineIndex < 0 || lineIndex >= lines.Length)
        {
            return null;
        }

        LineReads++;
        return lines[lineIndex];
    }

    public BuildFileIndex GetBuildFileIndex(string path)
    {
        if (_buildFileIndex.TryGetValue(path, out BuildFileIndex? cached))
        {
            return cached;
        }

        string[] lines = GetLines(path);
        BuildFileIndex index = BuildFileIndexBuilder.Build(lines);
        _buildFileIndex[path] = index;
        return index;
    }

    // Per M4 review 4 finding 14: cache the BuildFileXmlScanner results so the
    // per-project stop-gap scan does not re-parse the same XML for every project's
    // ScanRepoStopGapBuildProperties call.
    public IReadOnlyList<BuildFileXmlScanner.XmlFinding> GetXmlFindings(string path)
    {
        if (_xmlFindings.TryGetValue(path, out IReadOnlyList<BuildFileXmlScanner.XmlFinding>? cached))
        {
            return cached;
        }

        IReadOnlyList<BuildFileXmlScanner.XmlFinding> findings = BuildFileXmlScanner.Scan(path);
        _xmlFindings[path] = findings;
        return findings;
    }

    // The build files of the run: the walk of the repository, united with the
    // in-repository files the compiled projects imported (#1246 ruling 1), so
    // a file with another name (`eng/policy.msbuild`) or under a directory the
    // walk skips (`artifacts/`) is scanned when a project really imports it.
    public IReadOnlyList<string> GetBuildFiles()
    {
        if (_buildFiles is { } cached)
        {
            return cached;
        }

        List<string> files = [];
        WalkForBuildFiles(RepositoryRoot, files);
        HashSet<string> walked = new(files, _pathComparer);
        foreach (string imported in _importedBuildFiles)
        {
            if (walked.Add(imported))
            {
                files.Add(imported);
            }
        }

        files.Sort(StringComparer.Ordinal);
        _buildFiles = files;
        return files;
    }

    // #1246 ruling 1: adds the in-repository imports of every compiled
    // project (InRepositoryImports) to the run's build files. It must run
    // before the first GetBuildFiles, which fixes the set for the run: a
    // later call would leave scans that already ran without the files.
    public void AddImportedBuildFiles(IReadOnlyList<CompiledProject> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);
        if (_buildFiles is not null)
        {
            throw new InvalidOperationException("the imported build files must be added before the build files are first read");
        }

        foreach (CompiledProject project in projects)
        {
            _importedBuildFiles.UnionWith(InRepositoryImports(project));
        }
    }

    // The files a project imported that a finding may anchor at, in import
    // order and in the walk's spelling: the imports ImportedBuildFiles keeps
    // (under the repository root, not the project file, not build output)
    // that exist. ProfileImportedChange widens a profile change by the same
    // filter, so a file a finding anchors at and a file that joins the change
    // are decided once. MSBuild names a file through the spelling it reached
    // it by, so a root reached through a link may not match: that file only
    // loses the anchor, the fallback stays.
    public IEnumerable<string> InRepositoryImports(CompiledProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return ImportedBuildFiles.InRepository(project, Tracked, RepositoryRoot)
            .Select(static import => import.Path)
            .Where(static path => File.Exists(path));
    }

    // T2b, fail closed (the #1246 residual): the `<Import>` elements a
    // finding anchors at when the file the value was set in cannot hold it.
    // An import the anchor side drops - outside the repository, missing at
    // lint time, or build output (the complement of InRepositoryImports plus
    // its existence check) - still changed the evaluation, but the record
    // (schema 6) does not name which import pulled the defining file in, so
    // EVERY such import is a candidate: for each, the chain of importing
    // files (the importing file of the importing file ...) is walked to the
    // first one that is in the repository, exists and is not build output,
    // and that file's recorded `<Import>` line and column is the candidate
    // anchor. The project file itself is such a file, so an explicit
    // out-of-repository <Import> in the project file anchors at its own
    // line. The list keeps event order and holds every candidate once; the
    // caller emits the finding at each, so a candidate on a changed line
    // always reads as new in diff/profile mode and no unchanged candidate
    // can hide it. A chain that dead-ends (no recorded importer, no element
    // location, a cycle, nothing anchorable in the repository) yields no
    // anchor, and only when no import yields one does the caller keep
    // today's fallback (the project file, line 1). A later schema that
    // records the defining file of each value narrows this to one anchor.
    public IReadOnlyList<(string File, int Line, int Column)> ImportAnchors(CompiledProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (_importAnchors.TryGetValue(project, out IReadOnlyList<(string File, int Line, int Column)>? cached))
        {
            return cached;
        }

        // The map and the walk take the repository's own case rule
        // (PathHelper.PathCaseComparerFor — git's core.ignorecase, read
        // once per root), so an import spelled with another case is
        // neither a second entry nor a miss where the repository folds
        // case.
        Dictionary<string, BuildEvidenceImport> byPath = [with(PathHelper.PathCaseComparerFor(RepositoryRoot))];
        foreach (BuildEvidenceImport import in project.Imports)
        {
            _ = byPath.TryAdd(import.Path, import);
        }

        List<(string File, int Line, int Column)> anchors = [];
        HashSet<(string File, int Line, int Column)> seen = [];
        foreach (BuildEvidenceImport import in project.Imports)
        {
            if (CanHoldFindings(UnderRootAsWalked(import.Path), project))
            {
                continue;
            }

            if (ChainAnchor(import, byPath, project) is { } found && seen.Add(found))
            {
                anchors.Add(found);
            }
        }

        _importAnchors[project] = anchors;
        return anchors;
    }

    // One hop of the anchor walk: the <Import> element the record names is
    // in its ImportingFile; when that file can hold a finding the anchor is
    // its recorded location, and when it cannot the walk continues with the
    // record of how that file was itself imported, until a file that can
    // hold one, a dead end or a cycle stops it.
    private (string File, int Line, int Column)? ChainAnchor(BuildEvidenceImport import,
        Dictionary<string, BuildEvidenceImport> byPath, CompiledProject project)
    {
        HashSet<string> walked = [with(PathHelper.PathCaseComparerFor(RepositoryRoot)), import.Path];
        BuildEvidenceImport current = import;
        while (current.ImportingFile.Length > 0 && current.Line > 0)
        {
            if (CanHoldFindings(UnderRootAsWalked(current.ImportingFile), project))
            {
                return (UnderRootAsWalked(current.ImportingFile), current.Line, Math.Max(current.Column, 1));
            }

            if (!byPath.TryGetValue(current.ImportingFile, out BuildEvidenceImport? next)
                || !walked.Add(next.Path))
            {
                return null;
            }

            current = next;
        }

        return null;
    }

    // Whether an in-repository file can hold a finding: it must exist at
    // lint time and not be build output. The project file passes (its own
    // <Import> elements are anchors, and the fallback already anchors
    // there); ImportedBuildFiles additionally drops the project file as an
    // imported PATH, which never meets the walk - MSBuild reports no import
    // of the project file itself.
    private bool CanHoldFindings(string path, CompiledProject project)
    {
        return PathHelper.IsAbsolutePath(path)
            && PathHelper.IsUnder(path, RepositoryRoot)
            && !project.IsBuildOutput(path, Tracked)
            && File.Exists(path);
    }

    // The in-repository spelling the cache's own file set uses (the root as
    // given joined with the normalised relative key), so an anchor file and
    // a walked file are one key; a path outside the root is returned as
    // given, and IsUnder in CanHoldFindings refuses it.
    private string UnderRootAsWalked(string path)
    {
        string relative = PathHelper.ToRepoRelative(path, RepositoryRoot);
        return Path.Combine(RepositoryRoot, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    private void WalkForBuildFiles(string directory, List<string> sink)
    {
        foreach (string subdir in EnumerateDirectories(directory))
        {
            if (IsReparsePoint(subdir))
            {
                continue;
            }

            string name = Path.GetFileName(subdir);
            if (_excludedBuildFileDirectories.Contains(name))
            {
                continue;
            }

            // Per M4 review 5 finding 6: .lean-worker is skipped only under the
            // conditions the review describes (self-policy AND nothing tracked under
            // the directory). The check runs once per directory: it's cheap because
            // Tracked.IsTracked is O(log n) on the backing hash set.
            if (string.Equals(name, LeanWorkerDirectoryName, StringComparison.Ordinal) && ShouldSkipLeanWorker(subdir))
            {
                continue;
            }

            WalkForBuildFiles(subdir, sink);
        }

        foreach (string file in EnumerateFiles(directory))
        {
            CollectBuildFile(file, sink);
        }
    }

    private bool ShouldSkipLeanWorker(string absoluteDirectory)
    {
        // Per M4 review 5 finding 6: under --self-policy the operator's own
        // scratch dir at .lean-worker shouldn't pollute the result, but only
        // when nothing tracked lives underneath it (a real build file someone
        // added there must be scanned). The check is "directory isn't tracked
        // itself AND no tracked descendant". Outside --self-policy the gate
        // walks past the directory like any other: consumer checkouts don't
        // include the directory in the first place, and walking it doesn't open
        // any exemption path.
        if (!SelfPolicy)
        {
            return false;
        }

        if (Tracked.IsTracked(absoluteDirectory))
        {
            return false;
        }

        return !Tracked.HasAnyTrackedUnder(absoluteDirectory);
    }

    private static IEnumerable<string> EnumerateDirectories(string directory)
    {
        try
        {
            return Directory.EnumerateDirectories(directory);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> EnumerateFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void CollectBuildFile(string file, List<string> sink)
    {
        string name = Path.GetFileName(file);
        if (!IsBuildFileName(name))
        {
            return;
        }

        sink.Add(file);
    }

    private static bool IsBuildFileName(string name)
    {
        if (name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".targets", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string cfg in _configFileNames)
        {
            if (string.Equals(name, cfg, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReparsePoint(string path)
    {
        FileAttributes attrs;
        try
        {
            attrs = File.GetAttributes(path);
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }

        return attrs.HasFlag(FileAttributes.ReparsePoint);
    }
}
