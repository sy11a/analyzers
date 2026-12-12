using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test;

// Compares the xUnit test methods of every changed source file between the base
// ref and the head. A method counts as deleted when its key exists at the head
// in no index of its base file's project (a move within the project is a touch
// in the new file, not a deletion; a decoy in another project must not hide the
// deletion). A base file whose project is gone at the head, or that never had
// one, matches only the same path at the head; nothing with a null project
// stands in for it. A method counts as touched when it is new or its head
// declaration lines are in the changed-lines map. A test that stays in its
// project but is newly disabled with Skip counts as deleted too.
// The head file that `git diff -M` pairs with a base file also stands in for
// its tests (#752, R-073): a whole project directory that moved keeps its
// tests, while a new file elsewhere that git did not pair cannot hide a
// deletion.
internal static class TestChangeAnalyzer
{
    // The affected-mode entry point: the changed lines (R-070) of the same
    // comparison as the change set, then the test-method diff (R-073). A full
    // run has no base, so it never calls this.
    // The changed lines follow renames (#730): a moved file's tests count as
    // touched, and its lines need coverage (R-080) only where they were
    // edited. An unstaged plain mv counts as a rename too (#731).
    // The deleted-test check does not depend on it: it compares
    // path-independent method keys per project over the change set's paths,
    // and `GetAsync` still lists both the old and the new path.
    public static async Task<TestChangeAnalysis> DiffAsync(
        string repositoryRoot,
        ChangeSet changeSet,
        CancellationToken ct)
    {
        (ChangedLines changedLines, IReadOnlyDictionary<string, string> renames) =
            await GitChanges.GetChangedLinesAndRenamesPairingMovesAsync(repositoryRoot, changeSet.BaseSha, "sy11a-test-affected-", ct).ConfigureAwait(false);
        return await AnalyzeAsync(repositoryRoot, changeSet, changedLines, renames, ct).ConfigureAwait(false);
    }

    // `renames` maps a renamed file's head path to its base path (#752).
    public static async Task<TestChangeAnalysis> AnalyzeAsync(
        string repositoryRoot,
        ChangeSet changeSet,
        ChangedLines changedLines,
        IReadOnlyDictionary<string, string> renames,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(changeSet);
        ArgumentNullException.ThrowIfNull(changedLines);
        ArgumentNullException.ThrowIfNull(renames);

        List<string> changedSources = [.. changeSet.ChangedFiles.Where(path => IsSourcePath(path))];
        if (changedSources.Count is 0)
        {
            return new TestChangeAnalysis([], new HashSet<string>(StringComparer.Ordinal), changedLines, HeadProjectFiles: []);
        }

        List<string> baseProjectFiles = [.. (await GitChanges.ListFilesAtAsync(repositoryRoot, changeSet.BaseSha, ct).ConfigureAwait(false))
            .Where(static path => IsProjectPath(path)),];
        List<string> headProjectFiles = [.. (await GitChanges.ListWorkingTreeFilesAsync(repositoryRoot, ct).ConfigureAwait(false))
            .Where(static path => IsProjectPath(path)),];
        Dictionary<string, string> baseTexts = [with(global::System.StringComparer.Ordinal)];
        Dictionary<string, string> headTexts = [with(global::System.StringComparer.Ordinal)];
        foreach (string path in changedSources)
        {
            string? baseText = await GitChanges.ReadAtAsync(repositoryRoot, changeSet.BaseSha, path, ct).ConfigureAwait(false);
            if (baseText is not null)
            {
                baseTexts[path] = baseText;
            }

            string? headText = TryReadHeadText(repositoryRoot, path);
            if (headText is not null)
            {
                headTexts[path] = headText;
            }
        }

        return Compare(
            new TestChangeInputs(
                changedSources,
                baseTexts,
                headTexts,
                changedLines,
                headProjectFiles,
                path => ProjectOf(baseProjectFiles, path),
                path => ProjectOf(headProjectFiles, path),
                renames),
            ct);
    }

    // The pure comparison step: parses the indexes of the given texts and
    // diffs the test methods, with no process starts and no file access.
    // The inputs are one record (TestChangeInputs), so the comparison
    // takes one argument, and the guard run of that argument is the one
    // refusal the callers of the old parameter list wrote eight times.
    internal static TestChangeAnalysis Compare(TestChangeInputs inputs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        List<string> sources = [.. inputs.ChangedSources.Where(path => IsSourcePath(path))];
        Dictionary<string, TestMethodIndex> baseIndexes = [with(global::System.StringComparer.Ordinal)];
        Dictionary<string, TestMethodIndex> headIndexes = [with(global::System.StringComparer.Ordinal)];
        foreach (string path in sources)
        {
            if (inputs.BaseTexts.TryGetValue(path, out string? baseText))
            {
                baseIndexes[path] = TestMethodIndex.Parse(baseText, ct);
            }

            if (inputs.HeadTexts.TryGetValue(path, out string? headText))
            {
                headIndexes[path] = TestMethodIndex.Parse(headText, ct);
            }
        }

        Dictionary<string, string?> baseProjectByPath = [with(StringComparer.Ordinal)];
        Dictionary<string, string?> headProjectByPath = [with(StringComparer.Ordinal)];
        foreach (string path in sources)
        {
            baseProjectByPath[path] = inputs.BaseProjectOf(path);
            headProjectByPath[path] = inputs.HeadProjectOf(path);
        }

        HashSet<string> baseKeys = KeysOf(baseIndexes);
        Dictionary<string, Dictionary<string, (string Path, TestMethodDeclaration Declaration)>> headByProject =
            HeadTestsByProject(headIndexes, headProjectByPath);

        List<DeletedTest> deleted = DeletedTests(sources, baseIndexes, baseProjectByPath, headByProject, headIndexes, PairedHeadPaths(inputs.Renames));
        HashSet<string> touched = TouchedTests(sources, headIndexes, baseKeys, inputs.ChangedLines);
        return new TestChangeAnalysis(deleted, touched, inputs.ChangedLines, inputs.HeadProjectFiles)
        {
            Indexes = new TestChangeIndexes(baseIndexes, headIndexes, baseProjectByPath, headProjectByPath),
        };
    }

    // The pairs inverted: base path -> the head path git paired with it. The
    // map's values are raw base paths and its keys normalised head paths; a
    // base path paired twice keeps the first pair.
    private static Dictionary<string, string> PairedHeadPaths(IReadOnlyDictionary<string, string> renames)
    {
        Dictionary<string, string> byBase = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, string> pair in renames)
        {
            _ = byBase.TryAdd(pair.Value, pair.Key);
        }

        return byBase;
    }

    private static HashSet<string> KeysOf(Dictionary<string, TestMethodIndex> indexes)
    {
        HashSet<string> keys = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, TestMethodIndex> entry in indexes)
        {
            foreach (string key in entry.Value.Methods.Keys)
            {
                _ = keys.Add(key);
            }
        }

        return keys;
    }

    // Head tests grouped by project: project key → method key → the head file
    // and declaration that carries it. A head file with a null project is left
    // out: nothing without a project ever stands in for a base test.
    private static Dictionary<string, Dictionary<string, (string Path, TestMethodDeclaration Declaration)>> HeadTestsByProject(
        Dictionary<string, TestMethodIndex> headIndexes,
        Dictionary<string, string?> projectByPath)
    {
        Dictionary<string, Dictionary<string, (string Path, TestMethodDeclaration Declaration)>> byProject =
            [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, TestMethodIndex> entry in headIndexes)
        {
            string? project = projectByPath[entry.Key];
            if (project is null)
            {
                continue;
            }

            if (!byProject.TryGetValue(project, out Dictionary<string, (string Path, TestMethodDeclaration Declaration)>? tests))
            {
                tests = [with(StringComparer.Ordinal)];
                byProject[project] = tests;
            }

            foreach (KeyValuePair<string, TestMethodDeclaration> method in entry.Value.Methods)
            {
                tests[method.Key] = (entry.Key, method.Value);
            }
        }

        return byProject;
    }

    // Over the union of all changed files, scoped to projects: a base test
    // counts as still present only when its key exists at the head in the
    // same project as its base file, and that project is not null, so a
    // same-named decoy in any other file or project cannot hide the
    // deletion. A base file with a null project matches only the same path
    // at the head, whose index must still carry the key. A test still
    // present in its project but newly disabled with Skip is reported as
    // deleted too, at the head file and line; one already skipped at the
    // base is not reported.
    private static List<DeletedTest> DeletedTests(
        List<string> changedSources,
        Dictionary<string, TestMethodIndex> baseIndexes,
        Dictionary<string, string?> projectByPath,
        Dictionary<string, Dictionary<string, (string Path, TestMethodDeclaration Declaration)>> headByProject,
        Dictionary<string, TestMethodIndex> headIndexes,
        Dictionary<string, string> pairedHeadPaths)
    {
        List<DeletedTest> deleted = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string path in changedSources)
        {
            if (!baseIndexes.TryGetValue(path, out TestMethodIndex? baseIndex))
            {
                continue;
            }

            string? project = projectByPath[path];
            Dictionary<string, (string Path, TestMethodDeclaration Declaration)>? headTests;
            if (project is not null)
            {
                _ = headByProject.TryGetValue(project, out headTests);
            }
            else
            {
                // The base file's project is gone at the head, or it never
                // had one: only the same path at the head can carry the key.
                headTests = SamePathHeadTests(path, headIndexes);
            }

            Dictionary<string, (string Path, TestMethodDeclaration Declaration)>? pairedTests =
                pairedHeadPaths.TryGetValue(path, out string? pairedPath) ? SamePathHeadTests(pairedPath, headIndexes) : null;

            foreach (TestMethodDeclaration declaration in baseIndex.Methods.Values
                .OrderBy(static d => d.StartLine)
                .ThenBy(static d => d.Key, StringComparer.Ordinal))
            {
                if (seen.Contains(declaration.Key))
                {
                    continue;
                }

                if (TryFindHead(declaration.Key, headTests, pairedTests, out (string Path, TestMethodDeclaration Declaration) head))
                {
                    if (!declaration.Skipped && head.Declaration.Skipped)
                    {
                        _ = seen.Add(declaration.Key);
                        deleted.Add(new DeletedTest(
                            declaration.Key,
                            head.Path,
                            head.Declaration.StartLine,
                            DeletedTestReason.Skipped));
                    }

                    continue;
                }

                _ = seen.Add(declaration.Key);
                deleted.Add(new DeletedTest(declaration.Key, path, declaration.StartLine, DeletedTestReason.Removed));
            }
        }

        return deleted;
    }

    // The head declaration standing in for a base test: the one in its
    // project, else the one in the head file git paired with its base file.
    private static bool TryFindHead(
        string key,
        Dictionary<string, (string Path, TestMethodDeclaration Declaration)>? projectTests,
        Dictionary<string, (string Path, TestMethodDeclaration Declaration)>? pairedTests,
        out (string Path, TestMethodDeclaration Declaration) head)
    {
        head = default;
        return (projectTests is not null && projectTests.TryGetValue(key, out head))
            || (pairedTests is not null && pairedTests.TryGetValue(key, out head));
    }

    // The head tests of one path: for a base file with a null project the
    // only head index that can carry its keys is the same path's, and the
    // head file a rename pair names is read the same way.
    private static Dictionary<string, (string Path, TestMethodDeclaration Declaration)>? SamePathHeadTests(
        string path,
        Dictionary<string, TestMethodIndex> headIndexes)
    {
        if (!headIndexes.TryGetValue(path, out TestMethodIndex? headIndex))
        {
            return null;
        }

        Dictionary<string, (string Path, TestMethodDeclaration Declaration)> tests = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, TestMethodDeclaration> method in headIndex.Methods)
        {
            tests[method.Key] = (path, method.Value);
        }

        return tests;
    }

    private static HashSet<string> TouchedTests(
        List<string> changedSources,
        Dictionary<string, TestMethodIndex> headIndexes,
        HashSet<string> baseKeys,
        ChangedLines changedLines)
    {
        HashSet<string> touched = [with(StringComparer.Ordinal)];
        foreach (string path in changedSources)
        {
            if (!headIndexes.TryGetValue(path, out TestMethodIndex? headIndex))
            {
                continue;
            }

            foreach (KeyValuePair<string, TestMethodDeclaration> entry in headIndex.Methods)
            {
                TestMethodDeclaration declaration = entry.Value;
                if (!baseKeys.Contains(declaration.Key)
                    || changedLines.TouchesOrDeletesWithin(path, declaration.StartLine, declaration.EndLine))
                {
                    _ = touched.Add(declaration.Key);
                }
            }
        }

        return touched;
    }

    // The project of a repository-relative path, one pure rule shared by
    // both resolvers: the deepest directory among the given `*.csproj`
    // files' directories that is the path's own directory or an ancestor of
    // it, or null when no project contains the path. The empty string is
    // the repository root itself. `projectFiles` holds repository-relative
    // `*.csproj` paths.
    internal static string? ProjectOf(IReadOnlyCollection<string> projectFiles, string path)
    {
        ArgumentNullException.ThrowIfNull(projectFiles);
        ArgumentNullException.ThrowIfNull(path);

        List<string> directories = [.. projectFiles.Select(static p => GetProjectDirectory(p))];
        return DeepestContaining(directories, path);
    }

    // The same rule over directories: the deepest directory in the given
    // collection that contains the path (is the path's own directory or an
    // ancestor of it), or null when no directory contains it. Both the
    // repository-relative project directory (forward slashes, ordinal) and
    // the empty string for the repository root are accepted.
    internal static string? DeepestContaining(IReadOnlyCollection<string> projectDirectories, string path)
    {
        ArgumentNullException.ThrowIfNull(projectDirectories);
        ArgumentNullException.ThrowIfNull(path);

        string? deepest = null;
        foreach (string directory in projectDirectories)
        {
            bool contains = directory.Length is 0
                || path.StartsWith(directory + "/", StringComparison.Ordinal);
            if (contains && (deepest is null || directory.Length > deepest.Length))
            {
                deepest = directory;
            }
        }

        return deepest;
    }

    // The directory of a repository-relative `*.csproj` path (forward slashes,
    // ordinal), or the empty string for a project declared at the repository
    // root. Shared with the coverage wrapper.
    internal static string GetProjectDirectory(string projectFile)
    {
        int lastSlash = projectFile.LastIndexOf('/', StringComparison.Ordinal);
        return lastSlash < 0 ? string.Empty : projectFile[..lastSlash];
    }

    private static bool IsProjectPath(string path) => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    // The head text is the file on disk; a file the run cannot read counts as
    // gone, the same as a deletion.
    private static string? TryReadHeadText(string repositoryRoot, string path)
    {
        string fullPath = PathHelper.CombineUnderRoot(repositoryRoot, path);
        try
        {
            return File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (System.Security.SecurityException)
        {
            return null;
        }
    }

    private static bool IsSourcePath(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
