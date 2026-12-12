using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// #1246 ruling 1 follow-up: the working-tree change widened by the untracked
// files the build imported. WorkspaceChange counts an untracked file only by
// its name and place (a *.cs under a project, a *.csproj, a Directory.Build.* /
// .editorconfig / *.globalconfig on a project's directory chain); a file pulled
// in by an explicit <Import> (`eng/tier.props`) is none of those, so it stayed
// out of the change. Since the lint anchors SY-TIERROLE and SY-BUILDPROP at the
// in-repository file a project imported, a bypass declared in such a new file
// was then judged on unchanged lines - a pre-existing "bypass in force" instead
// of a new one that fails. The build record names every file each evaluation
// imported, so every import the anchor side may anchor at (ImportedBuildFiles,
// the filter BypassFileCache.InRepositoryImports runs: under the repository
// root, not the project file, not build output) that is not tracked and not
// yet in the change joins it as a whole file: it did not exist at the base,
// every line of it is new. An untracked file that is ignored but not build
// output (an `eng/local.props` in .gitignore) joins too, since a finding
// anchors there; restore's obj/*.nuget.g.props is build output and stays out,
// ignored or not. No existence check: the record proves the file was there at
// evaluation, and a file the build deleted still set what it set.
// Tracked imports are left alone: their diff against the base is in the
// change, so a pre-existing bypass stays in force — except a tracked
// import under a gitlink the diff moved (mode 160000): a submodule bump
// shows only the gitlink in the diff, never a path inside it, so every
// such import joins as a whole file and a bypass the bump brings into an
// imported submodule file counts as new, not in force (#1246 follow-up,
// fail closed: the commit that moved the gitlink owns what the moved
// commit contains).
// With the tracked listing unavailable the change is returned as it is: the
// pipeline reports that SY-GIT problem, and counting every import as new would
// fail every pre-existing bypass.
internal static class ProfileImportedChange
{
    public static WorkingTreeChange Widen(WorkingTreeChange change, BuildEvidence? evidence, TrackedFiles trackedFiles, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(trackedFiles);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        if (evidence is null || !trackedFiles.GitAvailable)
        {
            return change;
        }

        // The rebuilt map keys each entry by its disk path (GetDiskPath), the
        // raw key the original map was built from, so the new ChangedLines
        // normalises to the same keys and reverses to the same disk paths.
        // The map and the lookups below take the repository's own case rule
        // (PathHelper.PathCaseComparerFor — the tracked listing's own rule,
        // git's core.ignorecase read once per root) — so an import spelled
        // with another case is neither a second entry nor a false "new".
        Dictionary<string, ChangedFileLines> files = [with(PathHelper.PathCaseComparerFor(repositoryRoot))];
        foreach (KeyValuePair<string, ChangedFileLines> entry in change.Lines.Files)
        {
            files[change.Lines.GetDiskPath(entry.Key)] = entry.Value;
        }

        bool widened = false;
        foreach (BuildEvidenceProject project in evidence.Projects)
        {
            CompiledProject scope = BuildEvidenceProjects.ImportScopeOf(project);
            foreach (InRepositoryImport imported in ImportedBuildFiles.InRepository(scope, trackedFiles, repositoryRoot))
            {
                if (IsNewImport(imported, change, trackedFiles)
                    && files.TryAdd(imported.Relative, new ChangedFileLines(WholeFile: true, [])))
                {
                    widened = true;
                }
            }
        }

        return widened ? change with { Lines = new ChangedLines(files, repositoryRoot) } : change;
    }

    private static bool IsNewImport(InRepositoryImport imported, WorkingTreeChange change, TrackedFiles trackedFiles)
    {
        if (imported.Relative.Length is 0)
        {
            return false;
        }

        if (trackedFiles.IsTracked(imported.Path))
        {
            // A tracked import is judged by its diff against the base —
            // unless it lies under a gitlink the diff moved: the diff holds
            // only the gitlink, never the file's own lines, so the whole
            // file counts as new.
            return change.Lines.IsUnderChangedGitlink(imported.Relative);
        }

        return !change.Lines.IsChanged(imported.Relative);
    }
}
